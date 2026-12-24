using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Rts.Core.Vision;
using Rts.Core.World;

namespace Rts.Core.AI;

/// <summary>
/// Fair, deterministic skirmish AI controller (BB-D02 Base/Economy + BB-D03 Combat/Difficulty).
/// Reads ONLY <see cref="SimWorld.CreateSnapshotForPlayer"/>, <see cref="SimWorld.GetPlayerMap"/>,
/// and <see cref="SimWorld.CanPlaceBuilding"/>, and acts exclusively via <see cref="SimWorld.EnqueueCommand"/>.
/// Uses strictly integer math and its own seeded <see cref="SimRng"/>. Zero fog-of-war cheating.
/// </summary>
public sealed class SkirmishAiController
{
    private const string PowerPlantId = "power_plant";
    private const string RefineryId = "refinery";
    private const string BarracksId = "barracks";
    private const string WarFactoryId = "war_factory";
    private const string AirfieldId = "airfield";
    private const string PillboxId = "pillbox";
    private const string GunTurretId = "gun_turret";
    private const string FlakTurretId = "flak_turret";
    private const int FirstAttackJitterTicks = 600;
    private const int MaxExtraSquadUnits = 2;
    private const string HarvesterId = "harvester";
    private const string InfantryId = "infantry";
    private const string RocketInfantryId = "rocket_infantry";
    private const string LightTankId = "light_tank";
    private const string HeavyTankId = "heavy_tank";
    private const string BomberId = "bomber";

    private const int MaxPlacementRetriesBeforeCancel = 5;
    private const int PlacementCancelCooldownTicks = 600;
    private const int BaseDefenseRadiusTiles = 15;
    private const int DefenseReissueCooldownTicks = 60;
    private const int AntiStallThresholdTicks = 600;
    private const int CoreBaseReserveCredits = 2200;

    private readonly RulesDatabase _rules;
    private readonly SimRng _rng;

    // Reusable per-tick collections to keep Think() fast and low-allocation.
    private readonly List<BuildingSnapshot> _ownBuildings = new(32);
    private readonly List<BuildingSnapshot> _buildRadiusProviders = new(4);
    private readonly List<BuildingSnapshot> _enemyBuildings = new(32);
    private readonly List<Int2> _reservedClearTiles = new(16);
    private readonly List<UnitSnapshot> _ownHarvesters = new(8);
    private readonly List<UnitSnapshot> _ownCombatUnits = new(64);
    private readonly List<UnitSnapshot> _ownBombers = new(8);
    private readonly List<UnitSnapshot> _visibleEnemyUnits = new(64);
    private readonly List<int> _scratchUnitIds = new(64);
    private readonly Dictionary<int, int> _lastOwnHp = new(64);
    private readonly Dictionary<int, int> _currentOwnHp = new(64);
    private readonly HashSet<int> _retreatingUnitIds = new(16);
    private readonly HashSet<int> _activeAttackUnitIds = new(64);
    private readonly Dictionary<string, int> _placementCooldownUntilTick = new(StringComparer.Ordinal);
    private readonly List<Int2> _scoutWaypoints = new(16);

    private int _nextDecisionTick;
    private int _lastCommandTick;
    private string? _stalledBuildingDefId;
    private int _stalledBuildingAttempts;
    private string? _stalledDefenseDefId;
    private int _stalledDefenseAttempts;

    private bool _enemyAirSpotted;
    private bool _scoutWaypointsBuilt;
    private bool _orientationResolved;
    private bool _isFlippedStart;
    private int _scoutUnitId = -1;
    private Int2? _scoutGoalTile;
    private int _scoutStalledDecisions;
    private int _nextScoutTick;
    private int _scoutWaypointCursor;

    // Seeded variety, so two matches at the same difficulty do not play out identically.
    private readonly int _firstAttackTick;
    private int _extraSquadUnits;

    private int _attacksLaunched;
    private int _lastAttackLaunchTick = -10_000;
    private int _lastDefenseOrderTick = -10_000;
    private Int2? _lastDefenseTargetTile;
    private int _sweepSectorCursor;

    public int PlayerId { get; }
    public AiProfile Profile { get; }

    public SkirmishAiController(int playerId, RulesDatabase rules, AiProfile profile, ulong seed)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(profile);

        PlayerId = playerId;
        _rules = rules;
        Profile = profile;
        _rng = new SimRng(seed);
        _firstAttackTick = profile.FirstAttackMinTick + _rng.NextInt(0, FirstAttackJitterTicks + 1);
        _extraSquadUnits = _rng.NextInt(0, MaxExtraSquadUnits + 1);
        _nextDecisionTick = 0;
        _lastCommandTick = 0;
    }

    /// <summary>
    /// Called by the host before each <see cref="SimWorld.Step"/>. Does nothing on ticks that are not its turn.
    /// </summary>
    public void Think(SimWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);

        int tick = world.CurrentTick;
        if (tick < _nextDecisionTick)
        {
            return;
        }

        _nextDecisionTick = tick + Profile.DecisionIntervalTicks;

        SimSnapshot snapshot = world.CreateSnapshotForPlayer(PlayerId);
        if (snapshot.Match.Phase == MatchPhase.Ended)
        {
            return;
        }

        PlayerSnapshot? self = snapshot.GetPlayer(PlayerId);
        if (self is null || self.IsDefeated)
        {
            return;
        }

        PlayerMap knownMap = world.GetPlayerMap(PlayerId);

        CollectVisibleState(snapshot);
        if (_ownBuildings.Count == 0 && _ownCombatUnits.Count == 0 && _ownBombers.Count == 0)
        {
            return;
        }

        Int2 homeTile = GetHomeCenterTile(snapshot);
        Int2 homeCenter2x = GetHomeCenter2x(snapshot);
        if (!_orientationResolved)
        {
            _isFlippedStart = ComputeFlippedStart(homeCenter2x, snapshot.MapWidth, snapshot.MapHeight);
            _orientationResolved = true;
        }
        EnsureScoutWaypoints(snapshot, homeTile);
        Int2 stagingTile = ComputeStagingTile(snapshot, knownMap, homeTile, homeCenter2x, _isFlippedStart);

        bool baseUnderAttack = DetectBaseOrHarvesterThreat(snapshot, homeTile, out Int2? threatTile);

        // 1. Base management & economy
        ManageRepairs(world, self, tick);
        PlaceReadyStructures(world, snapshot, knownMap, self, tick);
        UpdateProducerRallyPoints(world, stagingTile, tick);
        string? queuedBase = QueueNextBaseStructure(world, self, tick);
        QueueNextDefense(world, self, queuedBase, tick);

        // 2. Unit production (harvesters + mixed combat roster + bombers)
        QueueUnits(world, self, baseUnderAttack, tick);

        // 3. Tactical control: retreat damaged tanks (Brutal), defend base, scout, attack waves, air strikes
        if (Profile.RetreatsDamagedTanks)
        {
            ManageDamagedTankRetreat(world, snapshot, homeTile, stagingTile, baseUnderAttack, tick);
        }

        bool defending = ManageBaseDefense(world, baseUnderAttack, threatTile, tick);
        ManageScouting(world, snapshot, knownMap, stagingTile, tick);
        if (!defending)
        {
            ManageAttackWaves(world, snapshot, knownMap, homeTile, stagingTile, tick);
        }
        ManageBombers(world, snapshot, homeCenter2x, tick);

        // 4. Anti-stall safeguard: never stay silent while able to spend or act.
        if (tick - _lastCommandTick >= AntiStallThresholdTicks)
        {
            TryAntiStallAction(world, snapshot, knownMap, self, stagingTile, tick);
        }
    }

    private void Enqueue(SimWorld world, ISimCommand command, int tick)
    {
        world.EnqueueCommand(command);
        _lastCommandTick = tick;
    }

    private void CollectVisibleState(SimSnapshot snapshot)
    {
        _ownBuildings.Clear();
        _buildRadiusProviders.Clear();
        _enemyBuildings.Clear();
        _reservedClearTiles.Clear();
        _ownHarvesters.Clear();
        _ownCombatUnits.Clear();
        _ownBombers.Clear();
        _visibleEnemyUnits.Clear();
        _currentOwnHp.Clear();

        for (int i = 0; i < snapshot.Buildings.Count; i++)
        {
            var b = snapshot.Buildings[i];
            if (b.OwnerId == PlayerId)
            {
                if (b.IsRemembered)
                {
                    continue;
                }

                _ownBuildings.Add(b);
                _currentOwnHp[b.Id] = b.Hp;

                if (b.ProvidesBuildRadius)
                {
                    _buildRadiusProviders.Add(b);
                }

                if (_rules.TryGetBuilding(b.DefId, out var def) && def is not null)
                {
                    if (def.DockOffset is { } dock)
                    {
                        _reservedClearTiles.Add(b.OriginTile + dock);
                    }

                    if (def.RallyOffset is { } rally)
                    {
                        _reservedClearTiles.Add(b.OriginTile + rally);
                    }
                }
            }
            else
            {
                // Includes both currently visible and fog-remembered enemy buildings (never hidden ones).
                _enemyBuildings.Add(b);
                if (b.DefId == AirfieldId)
                {
                    _enemyAirSpotted = true;
                }
            }
        }

        for (int i = 0; i < snapshot.Units.Count; i++)
        {
            var u = snapshot.Units[i];
            if (u.OwnerId == PlayerId)
            {
                _currentOwnHp[u.Id] = u.Hp;

                if (u.DefId == HarvesterId)
                {
                    _ownHarvesters.Add(u);
                }
                else if (u.Aircraft is not null)
                {
                    _ownBombers.Add(u);
                }
                else if (_rules.TryGetUnit(u.DefId, out var def) && def is not null && def.IsArmed)
                {
                    _ownCombatUnits.Add(u);
                }
            }
            else
            {
                // snapshot.Units only contains enemy units currently visible to PlayerId.
                _visibleEnemyUnits.Add(u);
                if (u.DefId == BomberId || u.AltitudeMilli > 0)
                {
                    _enemyAirSpotted = true;
                }
            }
        }

        _ownBuildings.Sort((a, b) => a.Id.CompareTo(b.Id));
        _buildRadiusProviders.Sort((a, b) => a.Id.CompareTo(b.Id));
        _enemyBuildings.Sort((a, b) => a.Id.CompareTo(b.Id));
        _ownHarvesters.Sort((a, b) => a.Id.CompareTo(b.Id));
        _ownCombatUnits.Sort((a, b) => a.Id.CompareTo(b.Id));
        _ownBombers.Sort((a, b) => a.Id.CompareTo(b.Id));
        _visibleEnemyUnits.Sort((a, b) => a.Id.CompareTo(b.Id));

        // Prune dead units from tracking sets deterministically.
        _retreatingUnitIds.RemoveWhere(id => !_currentOwnHp.ContainsKey(id));
        _activeAttackUnitIds.RemoveWhere(id => !_currentOwnHp.ContainsKey(id));
        if (_scoutUnitId >= 0 && !_currentOwnHp.ContainsKey(_scoutUnitId))
        {
            _scoutUnitId = -1;
            _scoutGoalTile = null;
            _scoutStalledDecisions = 0;
        }
    }

    private bool DetectBaseOrHarvesterThreat(SimSnapshot snapshot, Int2 homeTile, out Int2? threatTile)
    {
        threatTile = null;
        int mpt = snapshot.MilliPerTile;
        long defenseRadiusSq = (long)BaseDefenseRadiusTiles * BaseDefenseRadiusTiles;

        // 1. Check for visible enemy units near any own building or harvester.
        long bestDistSq = long.MaxValue;
        for (int e = 0; e < _visibleEnemyUnits.Count; e++)
        {
            var enemy = _visibleEnemyUnits[e];
            if (enemy.AltitudeMilli > 0 && !HasAntiAirUnit())
            {
                continue;
            }

            Int2 enemyTile = enemy.Pos.ToTile(mpt);
            bool nearAsset = false;

            for (int i = 0; i < _ownBuildings.Count; i++)
            {
                if (enemyTile.DistanceSquared(GetBuildingCenterTile(_ownBuildings[i])) <= defenseRadiusSq)
                {
                    nearAsset = true;
                    break;
                }
            }

            if (!nearAsset)
            {
                for (int i = 0; i < _ownHarvesters.Count; i++)
                {
                    Int2 hTile = _ownHarvesters[i].Pos.ToTile(mpt);
                    if (enemyTile.DistanceSquared(hTile) <= defenseRadiusSq)
                    {
                        nearAsset = true;
                        break;
                    }
                }
            }

            if (nearAsset)
            {
                long d = enemyTile.DistanceSquared(homeTile);
                if (d < bestDistSq ||
                    (d == bestDistSq && threatTile is { } prevThreat && CompareCanonicalTile(enemyTile, prevThreat, _isFlippedStart) < 0))
                {
                    bestDistSq = d;
                    threatTile = enemyTile;
                }
            }
        }

        // 2. Check for HP drops on own buildings or harvesters since last decision tick (works across any interval).
        if (threatTile is null)
        {
            for (int i = 0; i < _ownBuildings.Count; i++)
            {
                var b = _ownBuildings[i];
                if (_lastOwnHp.TryGetValue(b.Id, out int prevHp) && b.Hp < prevHp)
                {
                    threatTile = GetBuildingCenterTile(b);
                    break;
                }
            }
        }

        if (threatTile is null)
        {
            for (int i = 0; i < _ownHarvesters.Count; i++)
            {
                var h = _ownHarvesters[i];
                if (_lastOwnHp.TryGetValue(h.Id, out int prevHp) && h.Hp < prevHp)
                {
                    threatTile = h.Pos.ToTile(mpt);
                    break;
                }
            }
        }

        // 3. Check immediate attack events on our assets.
        if (threatTile is null)
        {
            for (int i = 0; i < snapshot.RecentAttacks.Count; i++)
            {
                var atk = snapshot.RecentAttacks[i];
                if (atk.TargetOwnerId == PlayerId)
                {
                    Int2 posTile = atk.ToPos.ToTile(mpt);
                    if (posTile.DistanceSquared(homeTile) <= defenseRadiusSq * 2)
                    {
                        threatTile = atk.IsFromHidden ? posTile : atk.FromPos.ToTile(mpt);
                        break;
                    }
                }
            }
        }

        // Refresh HP memory for next decision tick.
        _lastOwnHp.Clear();
        foreach (var kv in _currentOwnHp)
        {
            _lastOwnHp[kv.Key] = kv.Value;
        }

        return threatTile.HasValue;
    }

    private void ManageRepairs(SimWorld world, PlayerSnapshot self, int tick)
    {
        if (self.Credits < Profile.MinCreditsToRepair)
        {
            return;
        }

        for (int i = 0; i < _ownBuildings.Count; i++)
        {
            var b = _ownBuildings[i];
            if (b.Hp < b.MaxHp && !b.IsRepairing)
            {
                Enqueue(world, new RepairBuildingCommand(PlayerId, b.Id), tick);
            }
        }
    }

    private bool HasDamagedBuilding()
    {
        for (int i = 0; i < _ownBuildings.Count; i++)
        {
            if (_ownBuildings[i].Hp < _ownBuildings[i].MaxHp)
            {
                return true;
            }
        }

        return false;
    }

    private void PlaceReadyStructures(SimWorld world, SimSnapshot snapshot, PlayerMap knownMap, PlayerSnapshot self, int tick)
    {
        // Place at most one structure per decision tick so two ready queues never pick overlapping tiles before Step().
        if (TryPlaceReadyFromQueue(world, snapshot, knownMap, self.BuildingQueue, tick, ref _stalledBuildingDefId, ref _stalledBuildingAttempts))
        {
            return;
        }

        _ = TryPlaceReadyFromQueue(world, snapshot, knownMap, self.DefenseQueue, tick, ref _stalledDefenseDefId, ref _stalledDefenseAttempts);
    }

    private bool TryPlaceReadyFromQueue(
        SimWorld world,
        SimSnapshot snapshot,
        PlayerMap knownMap,
        ProductionQueueSnapshot queue,
        int tick,
        ref string? stalledDefId,
        ref int stalledAttempts)
    {
        if (!queue.IsReady || string.IsNullOrEmpty(queue.ActiveDefId))
        {
            return false;
        }

        string defId = queue.ActiveDefId;
        if (!_rules.TryGetBuilding(defId, out var def) || def is null)
        {
            return false;
        }

        bool relaxSpacing = stalledDefId == defId &&
                            stalledAttempts >= Profile.MaxPlacementRetriesBeforeRelaxSpacing;

        Int2? chosen = FindPlacementTile(world, snapshot, knownMap, defId, def, Profile.PlacementSpacingTiles);
        if (chosen is null && relaxSpacing && Profile.PlacementSpacingTiles > 0)
        {
            chosen = FindPlacementTile(world, snapshot, knownMap, defId, def, spacingTiles: 0);
        }

        if (chosen is { } tile)
        {
            Enqueue(world, new PlaceBuildingCommand(PlayerId, defId, tile), tick);
            if (stalledDefId == defId)
            {
                stalledDefId = null;
                stalledAttempts = 0;
            }
            return true;
        }

        if (stalledDefId == defId)
        {
            stalledAttempts++;
        }
        else
        {
            stalledDefId = defId;
            stalledAttempts = 1;
        }

        // Prevent permanent queue deadlock on cramped maps by canceling and cooling down unplaceable structures.
        if (stalledAttempts >= MaxPlacementRetriesBeforeCancel)
        {
            Enqueue(world, new CancelBuildCommand(PlayerId, defId), tick);
            _placementCooldownUntilTick[defId] = tick + PlacementCancelCooldownTicks;
            stalledDefId = null;
            stalledAttempts = 0;
        }

        return false;
    }

    private void UpdateProducerRallyPoints(SimWorld world, Int2 stagingTile, int tick)
    {
        for (int i = 0; i < _ownBuildings.Count; i++)
        {
            var b = _ownBuildings[i];
            if (!b.IsProducer || b.DefId == AirfieldId)
            {
                continue;
            }

            if (b.RallyPoint != stagingTile)
            {
                Enqueue(world, new SetRallyPointCommand(PlayerId, b.Id, stagingTile), tick);
            }
        }
    }

    private string? QueueNextBaseStructure(SimWorld world, PlayerSnapshot self, int tick)
    {
        if (self.BuildingQueue.ActiveDefId is not null || _buildRadiusProviders.Count == 0)
        {
            return null;
        }

        int powerPlants = CountOwnBuildings(PowerPlantId);
        int refineries = CountOwnBuildings(RefineryId);
        int barracks = CountOwnBuildings(BarracksId);
        int warFactories = CountOwnBuildings(WarFactoryId);
        int airfields = CountOwnBuildings(AirfieldId);

        if (self.IsLowPower && IsBuildingReadyToQueue(self, PowerPlantId, tick))
        {
            Enqueue(world, new QueueBuildCommand(PlayerId, PowerPlantId), tick);
            return PowerPlantId;
        }

        // Core opening always comes first (guarantees BB-D02 core base timing).
        string? nextDesired = null;
        if (powerPlants < 1)
        {
            nextDesired = PowerPlantId;
        }
        else if (refineries < 1)
        {
            nextDesired = RefineryId;
        }
        else if (barracks < IntMath.Min(1, Profile.DesiredBarracks))
        {
            nextDesired = BarracksId;
        }
        else if (warFactories < IntMath.Min(1, Profile.DesiredWarFactories))
        {
            nextDesired = WarFactoryId;
        }
        // Expansion phase: 2nd refinery, extra war factories, airfield (if UsesBombers), 3rd refinery, extra barracks.
        else if (refineries < IntMath.Min(2, Profile.DesiredRefineries) &&
                 self.Credits >= Profile.MinCreditsForSecondRefinery &&
                 IsBuildingReadyToQueue(self, RefineryId, tick))
        {
            nextDesired = RefineryId;
        }
        else if (warFactories < Profile.DesiredWarFactories &&
                 self.Credits >= 1400 &&
                 IsBuildingReadyToQueue(self, WarFactoryId, tick))
        {
            nextDesired = WarFactoryId;
        }
        else if (Profile.UsesBombers &&
                 airfields < 1 &&
                 self.Credits >= 1000 &&
                 IsBuildingReadyToQueue(self, AirfieldId, tick))
        {
            nextDesired = AirfieldId;
        }
        else if (refineries < Profile.DesiredRefineries &&
                 self.Credits >= 1600 &&
                 IsBuildingReadyToQueue(self, RefineryId, tick))
        {
            nextDesired = RefineryId;
        }
        else if (barracks < Profile.DesiredBarracks &&
                 self.Credits >= 800 &&
                 IsBuildingReadyToQueue(self, BarracksId, tick))
        {
            nextDesired = BarracksId;
        }

        if (nextDesired is null)
        {
            return null;
        }

        if (nextDesired != PowerPlantId && WouldCauseLowPower(self, nextDesired, pendingOtherDefId: null))
        {
            if (IsBuildingReadyToQueue(self, PowerPlantId, tick))
            {
                Enqueue(world, new QueueBuildCommand(PlayerId, PowerPlantId), tick);
                return PowerPlantId;
            }
            return null;
        }

        if (IsBuildingReadyToQueue(self, nextDesired, tick))
        {
            Enqueue(world, new QueueBuildCommand(PlayerId, nextDesired), tick);
            return nextDesired;
        }

        return null;
    }

    private void QueueNextDefense(SimWorld world, PlayerSnapshot self, string? justQueuedBaseDefId, int tick)
    {
        if (self.DefenseQueue.ActiveDefId is not null || _buildRadiusProviders.Count == 0)
        {
            return;
        }

        if (!HasCoreBase())
        {
            return;
        }

        int flakTurrets = CountOwnBuildings(FlakTurretId);
        int pillboxes = CountOwnBuildings(PillboxId);
        int gunTurrets = CountOwnBuildings(GunTurretId);

        string? nextDefense = null;

        // Reactive anti-air: build flak turrets promptly once an enemy bomber or airfield has been seen.
        if (_enemyAirSpotted &&
            flakTurrets < Profile.DesiredFlakWhenAirSpotted &&
            self.Credits >= 100 &&
            IsBuildingReadyToQueue(self, FlakTurretId, tick))
        {
            nextDefense = FlakTurretId;
        }
        else if (self.Credits >= Profile.MinCreditsForDefenses)
        {
            if (pillboxes < Profile.DesiredPillboxes && IsBuildingReadyToQueue(self, PillboxId, tick))
            {
                nextDefense = PillboxId;
            }
            else if (gunTurrets < Profile.DesiredGunTurrets && IsBuildingReadyToQueue(self, GunTurretId, tick))
            {
                nextDefense = GunTurretId;
            }
        }

        if (nextDefense is null)
        {
            return;
        }

        if (WouldCauseLowPower(self, nextDefense, justQueuedBaseDefId))
        {
            if (self.BuildingQueue.ActiveDefId is null &&
                justQueuedBaseDefId is null &&
                IsBuildingReadyToQueue(self, PowerPlantId, tick))
            {
                Enqueue(world, new QueueBuildCommand(PlayerId, PowerPlantId), tick);
            }
            return;
        }

        Enqueue(world, new QueueBuildCommand(PlayerId, nextDefense), tick);
    }

    private void QueueUnits(SimWorld world, PlayerSnapshot self, bool baseUnderAttack, int tick)
    {
        // 1. Replace lost harvesters first.
        int refineries = CountOwnBuildings(RefineryId);
        if (refineries > 0 && IsUnitUnlocked(self, HarvesterId))
        {
            int desiredHarvesters = refineries * Profile.HarvestersPerRefinery;
            int queuedHarvesters = CountQueuedInTab(self.VehicleQueue, HarvesterId);
            if (_ownHarvesters.Count == 0)
            {
                CancelProductionCompetingWithHarvester(world, self, tick);
            }

            if (_ownHarvesters.Count + queuedHarvesters < desiredHarvesters)
            {
                if (self.VehicleQueue.ActiveDefId is null)
                {
                    Enqueue(world, new QueueBuildCommand(PlayerId, HarvesterId), tick);
                }
                return;
            }
        }

        // Preserve funds for core War Factory unless under immediate attack or comfortably rich.
        bool coreReady = HasCoreBase();
        if (!coreReady && !baseUnderAttack && self.Credits < CoreBaseReserveCredits)
        {
            return;
        }

        // Avoid starving an active reactive flak turret when enemy air was just spotted.
        if (self.DefenseQueue.ActiveDefId == FlakTurretId && !self.DefenseQueue.IsReady && self.Credits < 700)
        {
            return;
        }

        // Repairs pause at zero credits, so let the money for one build up before starting more units.
        if (!baseUnderAttack && self.Credits < Profile.MinCreditsToRepair && HasDamagedBuilding())
        {
            return;
        }

        int totalArmy = _ownCombatUnits.Count +
                        CountActiveOrQueued(self.VehicleQueue) +
                        CountActiveOrQueued(self.InfantryQueue);

        // 2. Vehicles (Lancer Tank / Mauler Tank)
        if (self.VehicleQueue.ActiveDefId is null && totalArmy < Profile.MaxArmyUnits)
        {
            string? vehicleDef = PickNextVehicle(self);
            if (vehicleDef is not null && CanSpendOnCombatUnit(self, vehicleDef, coreReady, baseUnderAttack))
            {
                Enqueue(world, new QueueBuildCommand(PlayerId, vehicleDef), tick);
                totalArmy++;
            }
        }

        // 3. Infantry (Rifle Infantry / Rocket Infantry; favor rockets when enemy air is spotted)
        if (self.InfantryQueue.ActiveDefId is null && totalArmy < Profile.MaxArmyUnits)
        {
            int infWeightTotal = Profile.InfantryWeight + Profile.RocketWeight;
            int totalWeights = infWeightTotal + Profile.HeavyTankWeight + Profile.LightTankWeight;
            int currentInfantry = CountOwnUnits(InfantryId) + CountOwnUnits(RocketInfantryId);
            int maxInfantry = IntMath.Max(2, (Profile.MaxArmyUnits * infWeightTotal) / IntMath.Max(1, totalWeights));
            if (_enemyAirSpotted)
            {
                maxInfantry = IntMath.Min(Profile.MaxArmyUnits, maxInfantry + 4);
            }

            if (currentInfantry < maxInfantry || !IsUnitUnlocked(self, LightTankId))
            {
                string? infDef = PickNextInfantry(self);
                if (infDef is not null && CanSpendOnCombatUnit(self, infDef, coreReady, baseUnderAttack))
                {
                    Enqueue(world, new QueueBuildCommand(PlayerId, infDef), tick);
                }
            }
        }

        // 4. Aircraft (Vulture Bomber) when enabled by difficulty profile and a free pad exists.
        if (Profile.UsesBombers &&
            coreReady &&
            self.AircraftQueue.ActiveDefId is null &&
            IsUnitUnlocked(self, BomberId))
        {
            int queuedBombers = CountQueuedInTab(self.AircraftQueue, BomberId);
            int cap = IntMath.Min(Profile.MaxBombers, self.AircraftPads);
            if (self.AircraftCount + queuedBombers < cap && self.Credits >= 900)
            {
                Enqueue(world, new QueueBuildCommand(PlayerId, BomberId), tick);
            }
        }
    }

    /// <summary>
    /// With no harvester left there is no income, so whatever is half built would swallow the last credits and
    /// leave nothing for a replacement. Cancelling it refunds what it has cost so far.
    /// </summary>
    private void CancelProductionCompetingWithHarvester(SimWorld world, PlayerSnapshot self, int tick)
    {
        CancelActive(self.VehicleQueue);
        CancelActive(self.InfantryQueue);
        CancelActive(self.DefenseQueue);
        CancelActive(self.AircraftQueue);

        void CancelActive(ProductionQueueSnapshot queue)
        {
            if (queue.ActiveDefId is { } defId && defId != HarvesterId && !queue.IsReady)
            {
                Enqueue(world, new CancelBuildCommand(PlayerId, defId), tick);
            }
        }
    }

    private string? PickNextVehicle(PlayerSnapshot self)
    {
        bool canHeavy = IsUnitUnlocked(self, HeavyTankId);
        bool canLight = IsUnitUnlocked(self, LightTankId);
        if (!canHeavy && !canLight) return null;
        if (!canHeavy) return LightTankId;
        if (!canLight) return HeavyTankId;

        int heavyCount = CountOwnUnits(HeavyTankId);
        int lightCount = CountOwnUnits(LightTankId);

        // Keep at least 1 fast light tank early for scouting/raiding.
        if (lightCount == 0 && Profile.LightTankWeight > 0)
        {
            return LightTankId;
        }

        long heavyScore = (long)(heavyCount + 1) * IntMath.Max(1, Profile.LightTankWeight);
        long lightScore = (long)(lightCount + 1) * IntMath.Max(1, Profile.HeavyTankWeight);
        return heavyScore <= lightScore ? HeavyTankId : LightTankId;
    }

    private string? PickNextInfantry(PlayerSnapshot self)
    {
        bool canRocket = IsUnitUnlocked(self, RocketInfantryId);
        bool canRifle = IsUnitUnlocked(self, InfantryId);
        if (!canRocket && !canRifle) return null;
        if (!canRocket) return InfantryId;
        if (!canRifle) return RocketInfantryId;

        int rocketWeight = _enemyAirSpotted ? Profile.RocketWeight * 2 + 20 : Profile.RocketWeight;
        int rifleWeight = Profile.InfantryWeight;
        int rocketCount = CountOwnUnits(RocketInfantryId);
        int rifleCount = CountOwnUnits(InfantryId);

        long rocketScore = (long)(rocketCount + 1) * IntMath.Max(1, rifleWeight);
        long rifleScore = (long)(rifleCount + 1) * IntMath.Max(1, rocketWeight);
        return rocketScore <= rifleScore ? RocketInfantryId : InfantryId;
    }

    private bool CanSpendOnCombatUnit(PlayerSnapshot self, string unitDefId, bool coreReady, bool baseUnderAttack)
    {
        if (!_rules.TryGetUnit(unitDefId, out var def) || def is null)
        {
            return false;
        }

        if (baseUnderAttack)
        {
            return self.Credits >= IntMath.Min(def.Cost, 200);
        }

        if (!coreReady)
        {
            // Allow at most 1 early scout before War Factory is built.
            return _ownCombatUnits.Count == 0 && self.Credits >= CoreBaseReserveCredits;
        }

        if (self.BuildingQueue.ActiveDefId is not null && !self.BuildingQueue.IsReady && self.Credits < 400)
        {
            return false;
        }

        return self.Credits >= IntMath.Min(def.Cost / 2, 300);
    }

    private void ManageDamagedTankRetreat(
        SimWorld world,
        SimSnapshot snapshot,
        Int2 homeTile,
        Int2 stagingTile,
        bool baseUnderAttack,
        int tick)
    {
        if (baseUnderAttack || Profile.RetreatHpPct <= 0)
        {
            return;
        }

        int mpt = snapshot.MilliPerTile;
        _scratchUnitIds.Clear();

        for (int i = 0; i < _ownCombatUnits.Count; i++)
        {
            var u = _ownCombatUnits[i];
            if (u.DefId != LightTankId && u.DefId != HeavyTankId)
            {
                continue;
            }

            bool isDamaged = u.Hp * 100 <= u.MaxHp * Profile.RetreatHpPct;
            if (!isDamaged)
            {
                _retreatingUnitIds.Remove(u.Id);
                continue;
            }

            Int2 uTile = u.Pos.ToTile(mpt);
            if (uTile.DistanceSquared(homeTile) <= 100)
            {
                _retreatingUnitIds.Add(u.Id);
                continue;
            }

            if (!_retreatingUnitIds.Contains(u.Id) || u.Pos == u.PrevPos)
            {
                _retreatingUnitIds.Add(u.Id);
                _activeAttackUnitIds.Remove(u.Id);
                _scratchUnitIds.Add(u.Id);
            }
        }

        if (_scratchUnitIds.Count > 0)
        {
            Enqueue(world, new MoveUnitsCommand(PlayerId, _scratchUnitIds.ToArray(), stagingTile), tick);
        }
    }

    private bool ManageBaseDefense(
        SimWorld world,
        bool baseUnderAttack,
        Int2? threatTile,
        int tick)
    {
        if (!baseUnderAttack || threatTile is not { } target)
        {
            return false;
        }

        if (_ownCombatUnits.Count == 0)
        {
            return true;
        }

        bool targetShifted = _lastDefenseTargetTile is not { } prev || prev.DistanceSquared(target) > 16;
        if (!targetShifted && tick < _lastDefenseOrderTick + DefenseReissueCooldownTicks)
        {
            return true;
        }

        _scratchUnitIds.Clear();
        for (int i = 0; i < _ownCombatUnits.Count; i++)
        {
            var u = _ownCombatUnits[i];
            if (u.Id == _scoutUnitId && _ownCombatUnits.Count > 2)
            {
                continue;
            }
            _scratchUnitIds.Add(u.Id);
            _activeAttackUnitIds.Remove(u.Id);
            _retreatingUnitIds.Remove(u.Id);
        }

        if (_scratchUnitIds.Count > 0)
        {
            Enqueue(world, new AttackMoveCommand(PlayerId, _scratchUnitIds.ToArray(), target), tick);
            _lastDefenseOrderTick = tick;
            _lastDefenseTargetTile = target;
        }

        return true;
    }

    private void ManageScouting(SimWorld world, SimSnapshot snapshot, PlayerMap knownMap, Int2 stagingTile, int tick)
    {
        if (_ownCombatUnits.Count == 0)
        {
            return;
        }

        // If we already have a scout, check whether it spotted the enemy early, reached its goal, or stalled.
        if (_scoutUnitId >= 0)
        {
            UnitSnapshot? scout = FindOwnCombatUnit(_scoutUnitId);
            if (scout is null)
            {
                _scoutUnitId = -1;
                _scoutGoalTile = null;
                _scoutStalledDecisions = 0;
            }
            else
            {
                Int2 scoutTile = scout.Pos.ToTile(snapshot.MilliPerTile);

                // Respect FirstAttackMinTick: once a scout spots an enemy building early, pull it back to staging
                // instead of parking idle inside auto-acquire weapon range.
                if (tick < Profile.FirstAttackMinTick && _enemyBuildings.Count > 0 && IsNearKnownEnemyBuilding(scoutTile, radiusTiles: 9))
                {
                    if (_scoutGoalTile != stagingTile)
                    {
                        _scoutGoalTile = stagingTile;
                        _scoutStalledDecisions = 0;
                        _nextScoutTick = tick + Profile.ScoutIntervalTicks;
                        Enqueue(world, new MoveUnitsCommand(PlayerId, [scout.Id], stagingTile), tick);
                    }
                    return;
                }

                bool arrived = _scoutGoalTile is { } goal && scoutTile.ChebyshevDistance(goal) <= 3;
                bool stationary = scout.Pos == scout.PrevPos && scout.TargetEntityId is null;
                if (stationary)
                {
                    _scoutStalledDecisions++;
                }
                else
                {
                    _scoutStalledDecisions = 0;
                }

                if (!arrived && _scoutStalledDecisions < 2)
                {
                    return;
                }

                _scoutGoalTile = null;
                _scoutStalledDecisions = 0;
            }
        }

        if (tick < _nextScoutTick)
        {
            return;
        }

        Int2? nextTarget = PickNextUnexploredTile(snapshot, knownMap);
        if (nextTarget is not { } targetTile)
        {
            _nextScoutTick = tick + Profile.ScoutIntervalTicks;
            return;
        }

        UnitSnapshot? chosenScout = _scoutUnitId >= 0 ? FindOwnCombatUnit(_scoutUnitId) : PickScoutCandidate();
        if (chosenScout is null)
        {
            return;
        }

        _scoutUnitId = chosenScout.Id;
        _scoutGoalTile = targetTile;
        _scoutStalledDecisions = 0;
        _nextScoutTick = tick + Profile.ScoutIntervalTicks;
        _activeAttackUnitIds.Remove(chosenScout.Id);

        // Keep early scouting strictly non-aggressive until FirstAttackMinTick.
        ISimCommand cmd = (_enemyBuildings.Count == 0 || tick < Profile.FirstAttackMinTick)
            ? new MoveUnitsCommand(PlayerId, [chosenScout.Id], targetTile)
            : new AttackMoveCommand(PlayerId, [chosenScout.Id], targetTile);
        Enqueue(world, cmd, tick);
    }

    private bool IsNearKnownEnemyBuilding(Int2 tile, int radiusTiles)
    {
        long rSq = (long)radiusTiles * radiusTiles;
        for (int i = 0; i < _enemyBuildings.Count; i++)
        {
            if (tile.DistanceSquared(GetBuildingCenterTile(_enemyBuildings[i])) <= rSq)
            {
                return true;
            }
        }
        return false;
    }

    private void ManageAttackWaves(
        SimWorld world,
        SimSnapshot snapshot,
        PlayerMap knownMap,
        Int2 homeTile,
        Int2 stagingTile,
        int tick)
    {
        int mpt = snapshot.MilliPerTile;

        // 1. Keep any active attack wave pushing forward if it finished its last AttackMoveGoal.
        _scratchUnitIds.Clear();
        for (int i = 0; i < _ownCombatUnits.Count; i++)
        {
            var u = _ownCombatUnits[i];
            if (!_activeAttackUnitIds.Contains(u.Id) || _retreatingUnitIds.Contains(u.Id))
            {
                continue;
            }

            if (u.AttackMoveGoal is null && u.TargetEntityId is null && u.Pos == u.PrevPos)
            {
                _scratchUnitIds.Add(u.Id);
            }
        }

        if (_scratchUnitIds.Count > 0)
        {
            Int2? followUpTarget = PickAttackTargetTile(snapshot, knownMap, homeTile);
            if (followUpTarget is { } nextTarget)
            {
                Enqueue(world, new AttackMoveCommand(PlayerId, _scratchUnitIds.ToArray(), nextTarget), tick);
            }
        }

        // 2. Check if we can launch a new attack wave from gathered idle/rallying units.
        if (tick < _firstAttackTick)
        {
            return;
        }

        int rawNeeded = Profile.FirstSquadSize + _attacksLaunched * Profile.SquadGrowthPerAttack + _extraSquadUnits;
        int maxCap = IntMath.Max(Profile.FirstSquadSize, (Profile.MaxArmyUnits * 3) / 4);
        int neededSquad = IntMath.Min(rawNeeded, maxCap);

        _scratchUnitIds.Clear();
        for (int i = 0; i < _ownCombatUnits.Count; i++)
        {
            var u = _ownCombatUnits[i];
            if (u.Id == _scoutUnitId || _retreatingUnitIds.Contains(u.Id) || _activeAttackUnitIds.Contains(u.Id))
            {
                continue;
            }

            _scratchUnitIds.Add(u.Id);
        }

        bool readyToLaunch = _scratchUnitIds.Count >= neededSquad ||
                             (_ownCombatUnits.Count >= Profile.MaxArmyUnits - 1 && _scratchUnitIds.Count >= 2) ||
                             (_attacksLaunched > 0 && _scratchUnitIds.Count >= Profile.FirstSquadSize && tick >= _lastAttackLaunchTick + 1000);

        if (!readyToLaunch)
        {
            _scratchUnitIds.Clear();
            for (int i = 0; i < _ownCombatUnits.Count; i++)
            {
                var u = _ownCombatUnits[i];
                if (u.Id == _scoutUnitId || _retreatingUnitIds.Contains(u.Id) || _activeAttackUnitIds.Contains(u.Id))
                {
                    continue;
                }

                Int2 uTile = u.Pos.ToTile(mpt);
                if (u.AttackMoveGoal is null && u.TargetEntityId is null && u.Pos == u.PrevPos &&
                    uTile.DistanceSquared(stagingTile) > 25)
                {
                    _scratchUnitIds.Add(u.Id);
                }
            }

            if (_scratchUnitIds.Count > 0)
            {
                Enqueue(world, new AttackMoveCommand(PlayerId, _scratchUnitIds.ToArray(), stagingTile), tick);
            }
            return;
        }

        Int2? targetTile = PickAttackTargetTile(snapshot, knownMap, homeTile);
        if (targetTile is not { } attackTile)
        {
            return;
        }

        int[] waveIds = _scratchUnitIds.ToArray();
        for (int i = 0; i < waveIds.Length; i++)
        {
            _activeAttackUnitIds.Add(waveIds[i]);
        }

        Enqueue(world, new AttackMoveCommand(PlayerId, waveIds, attackTile), tick);
        _attacksLaunched++;
        _extraSquadUnits = _rng.NextInt(0, MaxExtraSquadUnits + 1);
        _lastAttackLaunchTick = tick;
    }

    private void ManageBombers(SimWorld world, SimSnapshot snapshot, Int2 homeCenter2x, int tick)
    {
        if (!Profile.UsesBombers || _ownBombers.Count == 0)
        {
            return;
        }

        _scratchUnitIds.Clear();
        for (int i = 0; i < _ownBombers.Count; i++)
        {
            var jet = _ownBombers[i];
            if (jet.Aircraft is { Phase: AircraftPhase.Parked, StrikeAim: null, StrikeTargetId: null } air &&
                air.Ammo == air.MaxAmmo && air.Ammo > 0)
            {
                _scratchUnitIds.Add(jet.Id);
            }
        }

        int minStrikeGroup = IntMath.Min(2, IntMath.Max(1, _ownBombers.Count));
        if (_scratchUnitIds.Count < minStrikeGroup)
        {
            return;
        }

        BuildingSnapshot? bestBuilding = PickBestBomberBuildingTarget(homeCenter2x);
        if (bestBuilding is not null)
        {
            Enqueue(world, new AttackTargetCommand(PlayerId, _scratchUnitIds.ToArray(), bestBuilding.Id), tick);
            return;
        }

        UnitSnapshot? bestUnit = null;
        int bestPriority = -1;
        long bestUnitDistSq = long.MaxValue;
        Int2 bestUnitTile = default;
        int mpt = snapshot.MilliPerTile;
        for (int i = 0; i < _visibleEnemyUnits.Count; i++)
        {
            var u = _visibleEnemyUnits[i];
            if (u.AltitudeMilli > 0)
            {
                continue;
            }

            int prio = u.DefId switch
            {
                HarvesterId => 4,
                HeavyTankId => 3,
                LightTankId => 2,
                _ => 1
            };

            Int2 uTile = u.Pos.ToTile(mpt);
            long distSq = DistSq2x(new Int2(uTile.X * 2, uTile.Y * 2), homeCenter2x);
            bool better = prio > bestPriority ||
                          (prio == bestPriority && (distSq < bestUnitDistSq ||
                           (distSq == bestUnitDistSq && bestUnit is not null &&
                            (CompareCanonicalTile(uTile, bestUnitTile, _isFlippedStart) < 0 ||
                             (uTile == bestUnitTile && u.Id < bestUnit.Id)))));
            if (better)
            {
                bestPriority = prio;
                bestUnitDistSq = distSq;
                bestUnitTile = uTile;
                bestUnit = u;
            }
        }

        if (bestUnit is not null)
        {
            Enqueue(world, new AttackTargetCommand(PlayerId, _scratchUnitIds.ToArray(), bestUnit.Id), tick);
        }
    }

    private void TryAntiStallAction(
        SimWorld world,
        SimSnapshot snapshot,
        PlayerMap knownMap,
        PlayerSnapshot self,
        Int2 stagingTile,
        int tick)
    {
        if (self.VehicleQueue.ActiveDefId is null)
        {
            string? veh = PickNextVehicle(self);
            if (veh is not null && _rules.TryGetUnit(veh, out var vd) && vd is not null && self.Credits >= vd.Cost)
            {
                Enqueue(world, new QueueBuildCommand(PlayerId, veh), tick);
                return;
            }
        }

        if (self.InfantryQueue.ActiveDefId is null)
        {
            string? inf = PickNextInfantry(self);
            if (inf is not null && _rules.TryGetUnit(inf, out var id) && id is not null && self.Credits >= id.Cost)
            {
                Enqueue(world, new QueueBuildCommand(PlayerId, inf), tick);
                return;
            }
        }

        if (_ownCombatUnits.Count > 0)
        {
            Int2 target = tick >= Profile.FirstAttackMinTick
                ? PickAttackTargetTile(snapshot, knownMap, GetHomeCenterTile(snapshot)) ?? stagingTile
                : stagingTile;
            _scratchUnitIds.Clear();
            for (int i = 0; i < _ownCombatUnits.Count; i++)
            {
                _scratchUnitIds.Add(_ownCombatUnits[i].Id);
            }
            Enqueue(world, new AttackMoveCommand(PlayerId, _scratchUnitIds.ToArray(), target), tick);
        }
    }

    private BuildingSnapshot? PickBestBomberBuildingTarget(Int2 homeCenter2x)
    {
        BuildingSnapshot? best = null;
        int bestScore = int.MinValue;
        long bestDistSq = long.MaxValue;
        Int2 bestCenter2x = default;

        for (int i = 0; i < _enemyBuildings.Count; i++)
        {
            var b = _enemyBuildings[i];
            int score = b.DefId switch
            {
                RefineryId => 90,
                PowerPlantId => 85,
                WarFactoryId => 80,
                "conyard" => 75,
                AirfieldId => 70,
                GunTurretId => 60,
                PillboxId => 50,
                FlakTurretId => 40,
                _ => 30
            };

            if (!b.IsRemembered)
            {
                score += 10;
            }

            Int2 bCenter2x = GetBuildingCenter2x(b);
            if (Profile.RetreatsDamagedTanks && b.DefId != PowerPlantId && b.DefId != FlakTurretId)
            {
                for (int f = 0; f < _enemyBuildings.Count; f++)
                {
                    var other = _enemyBuildings[f];
                    if (other.DefId == FlakTurretId && DistSq2x(bCenter2x, GetBuildingCenter2x(other)) <= 256)
                    {
                        score -= 25;
                        break;
                    }
                }
            }

            long distSq = DistSq2x(bCenter2x, homeCenter2x);
            bool better = score > bestScore ||
                          (score == bestScore && (distSq < bestDistSq ||
                           (distSq == bestDistSq && best is not null &&
                            (CompareCanonicalTile(bCenter2x, bestCenter2x, _isFlippedStart) < 0 ||
                             (bCenter2x == bestCenter2x && b.Id < best.Id)))));
            if (better)
            {
                bestScore = score;
                bestDistSq = distSq;
                bestCenter2x = bCenter2x;
                best = b;
            }
        }

        return best;
    }

    private Int2? PickAttackTargetTile(SimSnapshot snapshot, PlayerMap knownMap, Int2 homeTile)
    {
        Int2 homeCenter2x = GetHomeCenter2x(snapshot);
        BuildingSnapshot? bestBuilding = null;
        int bestPrio = -1;
        long bestDistSq = long.MaxValue;
        Int2 bestCenter2x = default;

        for (int i = 0; i < _enemyBuildings.Count; i++)
        {
            var b = _enemyBuildings[i];
            int prio = b.DefId switch
            {
                "conyard" => 6,
                WarFactoryId => 5,
                RefineryId => 4,
                BarracksId => 3,
                AirfieldId => 3,
                _ => 2
            };

            Int2 center2x = GetBuildingCenter2x(b);
            long d = DistSq2x(center2x, homeCenter2x);
            bool better = prio > bestPrio ||
                          (prio == bestPrio && (d < bestDistSq ||
                           (d == bestDistSq && bestBuilding is not null &&
                            (CompareCanonicalTile(center2x, bestCenter2x, _isFlippedStart) < 0 ||
                             (center2x == bestCenter2x && b.Id < bestBuilding.Id)))));
            if (better)
            {
                bestPrio = prio;
                bestDistSq = d;
                bestCenter2x = center2x;
                bestBuilding = b;
            }
        }

        if (bestBuilding is not null)
        {
            Int2 center = GetBuildingCenterTile(bestBuilding);
            return FindNearestPassableSymmetric(knownMap, center, maxRadius: 8, _isFlippedStart) ?? center;
        }

        Int2? nearestEnemy = null;
        long nearestUnitDistSq = long.MaxValue;
        int mpt = snapshot.MilliPerTile;
        for (int i = 0; i < _visibleEnemyUnits.Count; i++)
        {
            var u = _visibleEnemyUnits[i];
            if (u.AltitudeMilli > 0 && !HasAntiAirUnit())
            {
                continue;
            }

            Int2 tile = u.Pos.ToTile(mpt);
            long d = DistSq2x(new Int2(tile.X * 2, tile.Y * 2), homeCenter2x);
            if (d < nearestUnitDistSq ||
                (d == nearestUnitDistSq && nearestEnemy is { } prevEnemy && CompareCanonicalTile(tile, prevEnemy, _isFlippedStart) < 0))
            {
                nearestUnitDistSq = d;
                nearestEnemy = tile;
            }
        }

        if (nearestEnemy is { } enemyTile)
        {
            return FindNearestPassableSymmetric(knownMap, enemyTile, maxRadius: 8, _isFlippedStart) ?? enemyTile;
        }

        Int2? unexplored = PickNextUnexploredTile(snapshot, knownMap);
        if (unexplored.HasValue)
        {
            return unexplored;
        }

        if (_scoutWaypoints.Count > 0)
        {
            Int2 wp = _scoutWaypoints[_sweepSectorCursor % _scoutWaypoints.Count];
            _sweepSectorCursor++;
            return FindNearestPassableSymmetric(knownMap, wp, maxRadius: 8, _isFlippedStart) ?? wp;
        }

        return null;
    }

    private Int2? PickNextUnexploredTile(SimSnapshot snapshot, PlayerMap knownMap)
    {
        VisibilitySnapshot? vis = snapshot.Visibility;
        if (vis is null)
        {
            return null;
        }

        for (int attempt = 0; attempt < _scoutWaypoints.Count; attempt++)
        {
            int idx = (_scoutWaypointCursor + attempt) % _scoutWaypoints.Count;
            Int2 wp = _scoutWaypoints[idx];
            if (vis.GetState(wp) == VisibilityState.Unexplored)
            {
                Int2? passable = FindNearestPassableSymmetric(knownMap, wp, maxRadius: 8, _isFlippedStart);
                if (passable is { } tile)
                {
                    _scoutWaypointCursor = (idx + 1) % _scoutWaypoints.Count;
                    return tile;
                }
            }
        }

        int step = IntMath.Max(4, IntMath.Min(snapshot.MapWidth, snapshot.MapHeight) / 10);
        for (int y = step / 2; y < snapshot.MapHeight; y += step)
        {
            int sy = _isFlippedStart ? (snapshot.MapHeight - 1 - y) : y;
            for (int x = step / 2; x < snapshot.MapWidth; x += step)
            {
                int sx = _isFlippedStart ? (snapshot.MapWidth - 1 - x) : x;
                var candidate = new Int2(sx, sy);
                if (vis.GetState(candidate) == VisibilityState.Unexplored && knownMap.IsPassable(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private void EnsureScoutWaypoints(SimSnapshot snapshot, Int2 homeTile)
    {
        if (_scoutWaypointsBuilt)
        {
            return;
        }

        _scoutWaypointsBuilt = true;
        _scoutWaypoints.Clear();

        int w = snapshot.MapWidth;
        int h = snapshot.MapHeight;
        int marginX = IntMath.Clamp(w / 8, 4, 12);
        int marginY = IntMath.Clamp(h / 8, 4, 12);

        Int2 opposite = new(
            IntMath.Clamp(w - 1 - homeTile.X, marginX, w - 1 - marginX),
            IntMath.Clamp(h - 1 - homeTile.Y, marginY, h - 1 - marginY));

        Int2 Sym(int x, int y) => _isFlippedStart ? new Int2(w - 1 - x, h - 1 - y) : new Int2(x, y);
        int midX = (w - 1) / 2;
        int midY = (h - 1) / 2;

        _scoutWaypoints.Add(opposite);
        _scoutWaypoints.Add(Sym(w - 1 - marginX, marginY));
        _scoutWaypoints.Add(Sym(marginX, h - 1 - marginY));
        _scoutWaypoints.Add(Sym(midX, midY));
        _scoutWaypoints.Add(Sym(midX, marginY));
        _scoutWaypoints.Add(Sym(midX, h - 1 - marginY));
        _scoutWaypoints.Add(Sym(marginX, midY));
        _scoutWaypoints.Add(Sym(w - 1 - marginX, midY));
        _scoutWaypoints.Add(Sym(marginX, marginY));
        _scoutWaypoints.Add(Sym(w - 1 - marginX, h - 1 - marginY));

        // The likeliest enemy corner always comes first. The order of the rest varies by seed.
        for (int i = _scoutWaypoints.Count - 1; i > 1; i--)
        {
            int j = _rng.NextInt(1, i + 1);
            (_scoutWaypoints[i], _scoutWaypoints[j]) = (_scoutWaypoints[j], _scoutWaypoints[i]);
        }
    }

    private UnitSnapshot? PickScoutCandidate()
    {
        UnitSnapshot? fallback = null;
        for (int i = 0; i < _ownCombatUnits.Count; i++)
        {
            var u = _ownCombatUnits[i];
            if (_activeAttackUnitIds.Contains(u.Id) || _retreatingUnitIds.Contains(u.Id))
            {
                continue;
            }

            if (u.DefId == LightTankId)
            {
                return u;
            }

            if (fallback is null && u.DefId == InfantryId)
            {
                fallback = u;
            }
        }

        return fallback;
    }

    private UnitSnapshot? FindOwnCombatUnit(int unitId)
    {
        for (int i = 0; i < _ownCombatUnits.Count; i++)
        {
            if (_ownCombatUnits[i].Id == unitId)
            {
                return _ownCombatUnits[i];
            }
        }
        return null;
    }

    private Int2 GetHomeCenterTile(SimSnapshot snapshot)
    {
        if (_buildRadiusProviders.Count > 0)
        {
            return GetBuildingCenterTile(_buildRadiusProviders[0]);
        }

        if (_ownBuildings.Count > 0)
        {
            return GetBuildingCenterTile(_ownBuildings[0]);
        }

        if (_ownCombatUnits.Count > 0)
        {
            return _ownCombatUnits[0].Pos.ToTile(snapshot.MilliPerTile);
        }

        return new Int2(snapshot.MapWidth / 2, snapshot.MapHeight / 2);
    }

    private static Int2 ComputeStagingTile(
        SimSnapshot snapshot,
        PlayerMap knownMap,
        Int2 homeTile,
        Int2 homeCenter2x,
        bool flippedStart)
    {
        int centerX2 = snapshot.MapWidth - 1;
        int centerY2 = snapshot.MapHeight - 1;
        int dx = centerX2 - homeCenter2x.X;
        int dy = centerY2 - homeCenter2x.Y;
        int stepX = dx > 0 ? 7 : (dx < 0 ? -7 : 0);
        int stepY = dy > 0 ? 7 : (dy < 0 ? -7 : 0);

        var raw = new Int2(
            IntMath.Clamp(homeTile.X + stepX, 2, snapshot.MapWidth - 3),
            IntMath.Clamp(homeTile.Y + stepY, 2, snapshot.MapHeight - 3));

        return FindNearestPassableSymmetric(knownMap, raw, maxRadius: 10, flippedStart) ?? homeTile;
    }

    private Int2? FindPlacementTile(
        SimWorld world,
        SimSnapshot snapshot,
        PlayerMap knownMap,
        string defId,
        BuildingDef def,
        int spacingTiles)
    {
        if (_buildRadiusProviders.Count == 0)
        {
            return null;
        }

        Int2 anchorCenter2x = GetBuildingCenter2x(_buildRadiusProviders[0]);
        Int2 mapCenter2x = new(snapshot.MapWidth - 1, snapshot.MapHeight - 1);
        Int2? nearestOre = FindNearestKnownOreTile(knownMap, anchorCenter2x, _isFlippedStart);

        bool isRefinery = defId == RefineryId && nearestOre.HasValue;
        bool isDefense = def.Category == BuildingCategories.Defense;

        Int2? bestNoOre = null;
        long bestNoOreScore = long.MaxValue;
        Int2? bestAny = null;
        long bestAnyScore = long.MaxValue;

        int buildRadius = snapshot.BuildRadiusTiles;
        int fw = def.Footprint.X;
        int fh = def.Footprint.Y;

        for (int p = 0; p < _buildRadiusProviders.Count; p++)
        {
            var provider = _buildRadiusProviders[p];
            int minX = IntMath.Max(0, provider.OriginTile.X - buildRadius - fw + 1);
            int maxX = IntMath.Min(snapshot.MapWidth - fw, provider.OriginTile.X + provider.Footprint.X - 1 + buildRadius);
            int minY = IntMath.Max(0, provider.OriginTile.Y - buildRadius - fh + 1);
            int maxY = IntMath.Min(snapshot.MapHeight - fh, provider.OriginTile.Y + provider.Footprint.Y - 1 + buildRadius);

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    var origin = new Int2(x, y);
                    if (!world.CanPlaceBuilding(PlayerId, defId, origin))
                    {
                        continue;
                    }

                    if (!HasClearExitsAndSpacing(origin, def, knownMap, spacingTiles))
                    {
                        continue;
                    }

                    long score = ScorePlacement(origin, def, anchorCenter2x, mapCenter2x, nearestOre, isRefinery, isDefense);
                    bool coversOre = FootprintCoversKnownOre(origin, def.Footprint, knownMap);

                    if (!coversOre &&
                        (score < bestNoOreScore ||
                         (score == bestNoOreScore && bestNoOre is { } bno &&
                          CompareCanonicalFootprint(origin, bno, def.Footprint, _isFlippedStart) < 0)))
                    {
                        bestNoOreScore = score;
                        bestNoOre = origin;
                    }

                    if (score < bestAnyScore ||
                        (score == bestAnyScore && bestAny is { } ba &&
                         CompareCanonicalFootprint(origin, ba, def.Footprint, _isFlippedStart) < 0))
                    {
                        bestAnyScore = score;
                        bestAny = origin;
                    }
                }
            }
        }

        return bestNoOre ?? bestAny;
    }

    private bool HasClearExitsAndSpacing(Int2 origin, BuildingDef def, PlayerMap knownMap, int spacingTiles)
    {
        int newMinX = origin.X;
        int newMaxX = origin.X + def.Footprint.X - 1;
        int newMinY = origin.Y;
        int newMaxY = origin.Y + def.Footprint.Y - 1;

        for (int i = 0; i < _reservedClearTiles.Count; i++)
        {
            Int2 reserved = _reservedClearTiles[i];
            if (reserved.X >= newMinX && reserved.X <= newMaxX &&
                reserved.Y >= newMinY && reserved.Y <= newMaxY)
            {
                return false;
            }
        }

        if (def.DockOffset is { } dockOffset && !knownMap.IsPassable(origin + dockOffset))
        {
            return false;
        }

        if (def.RallyOffset is { } rallyOffset && !knownMap.IsPassable(origin + rallyOffset))
        {
            return false;
        }

        if (spacingTiles > 0)
        {
            for (int i = 0; i < _ownBuildings.Count; i++)
            {
                var other = _ownBuildings[i];
                int oMinX = other.OriginTile.X - spacingTiles;
                int oMaxX = other.OriginTile.X + other.Footprint.X - 1 + spacingTiles;
                int oMinY = other.OriginTile.Y - spacingTiles;
                int oMaxY = other.OriginTile.Y + other.Footprint.Y - 1 + spacingTiles;

                if (newMinX <= oMaxX && newMaxX >= oMinX && newMinY <= oMaxY && newMaxY >= oMinY)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool FootprintCoversKnownOre(Int2 origin, Int2 footprint, PlayerMap knownMap)
    {
        for (int dy = 0; dy < footprint.Y; dy++)
        {
            for (int dx = 0; dx < footprint.X; dx++)
            {
                if (knownMap.GetOre(new Int2(origin.X + dx, origin.Y + dy)) > 0)
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static long ScorePlacement(
        Int2 origin,
        BuildingDef def,
        Int2 anchorCenter2x,
        Int2 mapCenter2x,
        Int2? nearestOre,
        bool isRefinery,
        bool isDefense)
    {
        if (isRefinery && nearestOre is { } oreTile)
        {
            Int2 dock = def.DockOffset is { } d ? origin + d : origin;
            return DistSq2x(new Int2(dock.X * 2, dock.Y * 2), new Int2(oreTile.X * 2, oreTile.Y * 2));
        }

        Int2 center2x = new(origin.X * 2 + def.Footprint.X - 1, origin.Y * 2 + def.Footprint.Y - 1);
        if (isDefense)
        {
            return DistSq2x(center2x, mapCenter2x);
        }

        return DistSq2x(center2x, anchorCenter2x);
    }

    private Int2 GetHomeCenter2x(SimSnapshot snapshot)
    {
        if (_buildRadiusProviders.Count > 0)
        {
            return GetBuildingCenter2x(_buildRadiusProviders[0]);
        }

        if (_ownBuildings.Count > 0)
        {
            return GetBuildingCenter2x(_ownBuildings[0]);
        }

        if (_ownCombatUnits.Count > 0)
        {
            Int2 tile = _ownCombatUnits[0].Pos.ToTile(snapshot.MilliPerTile);
            return new Int2(tile.X * 2, tile.Y * 2);
        }

        return new Int2(snapshot.MapWidth - 1, snapshot.MapHeight - 1);
    }

    private static Int2 GetBuildingCenter2x(BuildingSnapshot building) =>
        new(building.OriginTile.X * 2 + building.Footprint.X - 1, building.OriginTile.Y * 2 + building.Footprint.Y - 1);

    private static long DistSq2x(Int2 a, Int2 b)
    {
        long dx = (long)a.X - b.X;
        long dy = (long)a.Y - b.Y;
        return dx * dx + dy * dy;
    }

    private static bool ComputeFlippedStart(Int2 homeCenter2x, int mapWidth, int mapHeight)
    {
        int centerX2 = mapWidth - 1;
        int centerY2 = mapHeight - 1;
        return homeCenter2x.X > centerX2 || (homeCenter2x.X == centerX2 && homeCenter2x.Y > centerY2);
    }

    private static int CompareCanonicalTile(Int2 a, Int2 b, bool flipped)
    {
        int ay = flipped ? -a.Y : a.Y;
        int by = flipped ? -b.Y : b.Y;
        int cmpY = ay.CompareTo(by);
        if (cmpY != 0)
        {
            return cmpY;
        }

        int ax = flipped ? -a.X : a.X;
        int bx = flipped ? -b.X : b.X;
        return ax.CompareTo(bx);
    }

    private static int CompareCanonicalFootprint(Int2 originA, Int2 originB, Int2 footprint, bool flipped)
    {
        int ay = flipped ? -(originA.Y + footprint.Y - 1) : originA.Y;
        int by = flipped ? -(originB.Y + footprint.Y - 1) : originB.Y;
        int cmpY = ay.CompareTo(by);
        if (cmpY != 0)
        {
            return cmpY;
        }

        int ax = flipped ? -(originA.X + footprint.X - 1) : originA.X;
        int bx = flipped ? -(originB.X + footprint.X - 1) : originB.X;
        return ax.CompareTo(bx);
    }

    private static Int2? FindNearestKnownOreTile(PlayerMap knownMap, Int2 fromCenter2x, bool flipped)
    {
        ReadOnlySpan<int> rawOre = knownMap.RawOre;
        int width = knownMap.Width;
        Int2? best = null;
        long bestDistSq = long.MaxValue;

        for (int i = 0; i < rawOre.Length; i++)
        {
            if (rawOre[i] <= 0)
            {
                continue;
            }

            var candidate = new Int2(i % width, i / width);
            if (!knownMap.IsPassable(candidate))
            {
                continue;
            }

            long distSq = DistSq2x(new Int2(candidate.X * 2, candidate.Y * 2), fromCenter2x);
            if (distSq < bestDistSq ||
                (distSq == bestDistSq && best is { } prev && CompareCanonicalTile(candidate, prev, flipped) < 0))
            {
                bestDistSq = distSq;
                best = candidate;
            }
        }

        return best;
    }

    private static Int2? FindNearestPassableSymmetric(PlayerMap knownMap, Int2 target, int maxRadius, bool flipped)
    {
        if (knownMap.IsPassable(target))
        {
            return target;
        }

        for (int r = 1; r <= maxRadius; r++)
        {
            Int2? best = null;
            long bestDistSq = long.MaxValue;
            int minY = IntMath.Max(0, target.Y - r);
            int maxY = IntMath.Min(knownMap.Height - 1, target.Y + r);
            int minX = IntMath.Max(0, target.X - r);
            int maxX = IntMath.Min(knownMap.Width - 1, target.X + r);

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    if (IntMath.Abs(x - target.X) != r && IntMath.Abs(y - target.Y) != r)
                    {
                        continue;
                    }

                    var candidate = new Int2(x, y);
                    if (!knownMap.IsPassable(candidate))
                    {
                        continue;
                    }

                    long distSq = candidate.DistanceSquared(target);
                    if (distSq < bestDistSq ||
                        (distSq == bestDistSq && best is { } prev && CompareCanonicalTile(candidate, prev, flipped) < 0))
                    {
                        bestDistSq = distSq;
                        best = candidate;
                    }
                }
            }

            if (best.HasValue)
            {
                return best;
            }
        }

        return null;
    }

    private bool HasCoreBase() =>
        CountOwnBuildings(RefineryId) >= 1 &&
        CountOwnBuildings(BarracksId) >= IntMath.Min(1, Profile.DesiredBarracks) &&
        CountOwnBuildings(WarFactoryId) >= IntMath.Min(1, Profile.DesiredWarFactories);

    private bool HasAntiAirUnit()
    {
        for (int i = 0; i < _ownCombatUnits.Count; i++)
        {
            if (_ownCombatUnits[i].DefId == RocketInfantryId)
            {
                return true;
            }
        }
        return false;
    }

    private bool IsBuildingReadyToQueue(PlayerSnapshot self, string defId, int tick)
    {
        if (_placementCooldownUntilTick.TryGetValue(defId, out int untilTick) && tick < untilTick)
        {
            return false;
        }

        return IsBuildingUnlocked(self, defId);
    }

    private bool WouldCauseLowPower(PlayerSnapshot self, string buildingDefId, string? pendingOtherDefId)
    {
        if (!_rules.TryGetBuilding(buildingDefId, out var def) || def is null || def.Power >= 0)
        {
            return false;
        }

        int pendingDraw = GetPowerDraw(self.BuildingQueue.ActiveDefId) +
                          GetPowerDraw(self.DefenseQueue.ActiveDefId) +
                          GetPowerDraw(pendingOtherDefId);

        int projectedConsumed = self.PowerConsumed + pendingDraw + (-def.Power);
        return projectedConsumed + Profile.PowerBufferMargin > self.PowerProduced;
    }

    private int GetPowerDraw(string? defId)
    {
        if (string.IsNullOrEmpty(defId))
        {
            return 0;
        }

        return _rules.TryGetBuilding(defId, out var def) && def is not null && def.Power < 0
            ? -def.Power
            : 0;
    }

    private int CountOwnBuildings(string defId)
    {
        int count = 0;
        for (int i = 0; i < _ownBuildings.Count; i++)
        {
            if (_ownBuildings[i].DefId == defId)
            {
                count++;
            }
        }
        return count;
    }

    private int CountOwnUnits(string defId)
    {
        int count = 0;
        for (int i = 0; i < _ownCombatUnits.Count; i++)
        {
            if (_ownCombatUnits[i].DefId == defId)
            {
                count++;
            }
        }
        return count;
    }

    private static bool IsBuildingUnlocked(PlayerSnapshot self, string defId)
    {
        for (int i = 0; i < self.AvailableBuildings.Count; i++)
        {
            var item = self.AvailableBuildings[i];
            if (item.DefId == defId)
            {
                return item.IsUnlocked;
            }
        }
        return false;
    }

    private static bool IsUnitUnlocked(PlayerSnapshot self, string defId)
    {
        for (int i = 0; i < self.AvailableUnits.Count; i++)
        {
            var item = self.AvailableUnits[i];
            if (item.DefId == defId)
            {
                return item.IsUnlocked;
            }
        }
        return false;
    }

    private static int CountActiveOrQueued(ProductionQueueSnapshot queue) =>
        (queue.ActiveDefId is not null ? 1 : 0) + queue.QueuedDefIds.Count;

    private static int CountQueuedInTab(ProductionQueueSnapshot queue, string defId)
    {
        int count = queue.ActiveDefId == defId ? 1 : 0;
        for (int i = 0; i < queue.QueuedDefIds.Count; i++)
        {
            if (queue.QueuedDefIds[i] == defId)
            {
                count++;
            }
        }
        return count;
    }

    private static Int2 GetBuildingCenterTile(BuildingSnapshot building) =>
        new(building.OriginTile.X + building.Footprint.X / 2, building.OriginTile.Y + building.Footprint.Y / 2);
}
