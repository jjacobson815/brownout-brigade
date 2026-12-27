using Rts.Core.AI;
using Rts.Core.Math;
using Rts.Core.Missions;
using Rts.Core.Progression;
using Rts.Core.Rules;
using Rts.Core.Units;
using Rts.Core.Vision;
using Rts.Core.World;

namespace Rts.Core.Simulation;

/// <summary>
/// Root deterministic 20 Hz simulation container.
/// </summary>
public sealed class SimWorld
{
    private readonly Dictionary<int, PlayerState> _players = new();
    private readonly Dictionary<int, ConcessionEligibility> _concession = new();
    private readonly List<PlayerState> _orderedPlayers = new();
    private readonly Dictionary<int, VisibilityGrid> _visibilityByPlayer = new();
    private readonly Dictionary<int, PlayerMap> _mapByPlayer = new();
    private readonly List<BuildingEntity> _buildings = new();
    private readonly List<UnitEntity> _units = new();
    private readonly List<ISimCommand> _tickCommands = new();
    private readonly List<int> _readyGroundUnitIds = new();
    private readonly List<Int2> _scratchWaypoints = new(128);
    private readonly List<UnitEntity> _scratchNeighbors = new(64);
    private readonly List<BombEntity> _bombs = new();
    private readonly List<AttackEventSnapshot> _lastTickAttacks = new();
    private readonly List<ExplosionEventSnapshot> _lastTickExplosions = new();
    private readonly List<DestructionEventSnapshot> _lastTickDestructions = new();
    private readonly Func<int, int> _allocateEntityId;
    private readonly AStarPathfinder _pathfinder = new();
    private readonly SpatialHash _spatialHash;
    private long _commandsProcessedCount;
    private bool _visionDirty = true;
    private bool _hasStepped;
    private int _lastVisionTopologyVersion = -1;
    private int _lastVisionOreVersion = -1;
    private MissionRuntime? _mission;

    public RulesDatabase Rules { get; }
    public SimRng Rng { get; }
    public GridMap Map { get; }
    public AStarPathfinder Pathfinder => _pathfinder;
    public SpatialHash SpatialHash => _spatialHash;
    public CommandQueue CommandQueue { get; } = new();
    public int CurrentTick { get; private set; }
    public MatchState Match { get; } = new();
    public MissionRuntime? ActiveMission => _mission;
    public IReadOnlyList<PlayerState> Players => _orderedPlayers;
    public IReadOnlyList<BuildingEntity> Buildings => _buildings;
    public IReadOnlyList<UnitEntity> Units => _units;
    public IReadOnlyList<BombEntity> Bombs => _bombs;
    public IReadOnlyList<AttackEventSnapshot> LastTickAttacks => _lastTickAttacks;
    public IReadOnlyList<ExplosionEventSnapshot> LastTickExplosions => _lastTickExplosions;
    public IReadOnlyList<DestructionEventSnapshot> LastTickDestructions => _lastTickDestructions;

    public SimWorld(RulesDatabase rules, ulong seed = 1, int mapWidth = 64, int mapHeight = 64, params int[] playerIds)
    {
        ArgumentNullException.ThrowIfNull(rules);
        Rules = rules;
        Rng = new SimRng(seed);
        Map = new GridMap(mapWidth, mapHeight, rules.Ore.MaxAmountPerTile);
        _spatialHash = new SpatialHash(mapWidth, mapHeight, rules.Sim.MilliPerTile);
        _allocateEntityId = AllocateEntityId;

        int[] ids = playerIds.Length > 0 ? playerIds : [1, 2];
        foreach (int id in ids.Distinct().OrderBy(x => x))
        {
            var player = new PlayerState(id, rules.Sim.StartingCredits);
            _players[id] = player;
            _concession[id] = new ConcessionEligibility(id, rules.Sim.TickRateHz);
            _orderedPlayers.Add(player);
            _visibilityByPlayer[id] = new VisibilityGrid(mapWidth, mapHeight);
            _mapByPlayer[id] = new PlayerMap(Map);
        }
    }

    public VisibilityGrid GetVisibility(int playerId)
    {
        EnsureVisionCurrent();
        if (!_visibilityByPlayer.TryGetValue(playerId, out var grid))
        {
            throw new KeyNotFoundException($"Unknown player ID {playerId}.");
        }
        return grid;
    }

    /// <summary>The ground as a player knows it.</summary>
    public PlayerMap GetPlayerMap(int playerId)
    {
        EnsureVisionCurrent();
        if (!_mapByPlayer.TryGetValue(playerId, out var map))
        {
            throw new KeyNotFoundException($"Unknown player ID {playerId}.");
        }
        return map;
    }

    private void EnsureVisionCurrent()
    {
        if (!_visionDirty && _lastVisionTopologyVersion == Map.TopologyVersion && _lastVisionOreVersion == Map.OreLayoutVersion)
        {
            return;
        }

        if (!_hasStepped)
        {
            // Looking at a map that is still being set up must not leave memories behind, or merely asking for a snapshot
            // would change the match.
            for (int i = 0; i < _orderedPlayers.Count; i++)
            {
                _visibilityByPlayer[_orderedPlayers[i].PlayerId].Clear();
                _mapByPlayer[_orderedPlayers[i].PlayerId].Clear();
            }
        }
        RefreshVision();
    }

    private void RefreshVision()
    {
        VisionSystem.UpdateAll(_orderedPlayers, _visibilityByPlayer, _units, _buildings, Map, Rules.Sim.MilliPerTile);
        for (int i = 0; i < _orderedPlayers.Count; i++)
        {
            int id = _orderedPlayers[i].PlayerId;
            _mapByPlayer[id].Update(id, _visibilityByPlayer[id], _buildings);
        }
        _visionDirty = false;
        _lastVisionTopologyVersion = Map.TopologyVersion;
        _lastVisionOreVersion = Map.OreLayoutVersion;
    }

    /// <summary>
    /// IDs are unique, but each player's come from a sequence of their own. With a shared one, the gaps between a player's
    /// IDs would count what everyone else is building.
    /// </summary>
    public int AllocateEntityId(int playerId)
    {
        var player = GetPlayer(playerId);
        return player.EntitiesCreated++ * _orderedPlayers.Count + _orderedPlayers.IndexOf(player) + 1;
    }

    public PlayerState GetPlayer(int playerId)
    {
        if (!_players.TryGetValue(playerId, out var player))
        {
            throw new KeyNotFoundException($"Unknown player ID {playerId}.");
        }
        return player;
    }

    public bool TryGetPlayer(int playerId, out PlayerState? player) => _players.TryGetValue(playerId, out player);

    public BuildingEntity? GetBuilding(int id)
    {
        for (int i = 0; i < _buildings.Count; i++)
        {
            if (_buildings[i].Id == id) return _buildings[i];
        }
        return null;
    }

    public UnitEntity? GetUnit(int id)
    {
        for (int i = 0; i < _units.Count; i++)
        {
            if (_units[i].Id == id) return _units[i];
        }
        return null;
    }

    /// <summary>
    /// Direct map setup helper for scenarios and tests before/between ticks.
    /// </summary>
    public BuildingEntity SpawnBuildingDirect(int playerId, string defId, Int2 originTile, bool spawnAttachedUnit = true)
    {
        var player = GetPlayer(playerId);
        var def = Rules.GetBuilding(defId);
        if (!Map.IsFootprintClear(originTile, def.Footprint))
        {
            throw new InvalidOperationException($"Cannot spawn building '{defId}' at {originTile}: footprint is blocked.");
        }

        int id = AllocateEntityId(playerId);
        var building = new BuildingEntity(id, player.PlayerId, defId, def, originTile);
        _buildings.Add(building);
        player.HasOwnedBuilding = true;
        Map.SetBuildingOccupancy(id, originTile, def.Footprint);
        PowerGrid.Recalculate(player, _buildings);

        if (spawnAttachedUnit && def.SpawnsUnitOnPlace is not null)
        {
            Int2 spawnTile = Map.FindNearestPassableTile(building.DockTile) ?? building.DockTile;
            SpawnUnitDirect(playerId, def.SpawnsUnitOnPlace, spawnTile);
        }

        _visionDirty = true;
        return building;
    }

    /// <summary>
    /// Direct unit setup helper for scenarios and tests. Aircraft start on a free pad of the player's lowest-ID airfield that
    /// has one, or in the air over <paramref name="tile"/> if there is none.
    /// </summary>
    public UnitEntity SpawnUnitDirect(int playerId, string defId, Int2 tile) =>
        SpawnUnit(playerId, defId, tile, AircraftSystem.FindAirfieldWithFreePad(playerId, null, _buildings, _units));

    private UnitEntity SpawnUnit(int playerId, string defId, Int2 tile, BuildingEntity? airfield)
    {
        var player = GetPlayer(playerId);
        var def = Rules.GetUnit(defId);
        Int2 spawnTile = def.Aircraft is not null || Map.IsPassable(tile) ? tile : (Map.FindNearestPassableTile(tile) ?? tile);
        var pos = MilliPos.FromTileCenter(spawnTile, Rules.Sim.MilliPerTile);

        int id = AllocateEntityId(playerId);
        var unit = new UnitEntity(id, player.PlayerId, defId, def, pos);
        if (unit.Aircraft is not null && airfield is not null)
        {
            AircraftSystem.TryPark(unit, airfield, _units, Rules.Sim.MilliPerTile);
        }
        _units.Add(unit);
        player.HasOwnedUnit = true;
        _visionDirty = true;
        return unit;
    }

    /// <summary>
    /// Pure read-only validation for placing a ready building on the map. The whole site must be in view, so a refusal never
    /// gives away something hidden.
    /// </summary>
    public bool CanPlaceBuilding(int playerId, string defId, Int2 originTile)
    {
        if (!TryGetPlayer(playerId, out var player) || player is null)
        {
            return false;
        }

        if (!Rules.TryGetBuilding(defId, out var def) || def is null)
        {
            return false;
        }

        var active = player.GetQueue(ProductionQueue.TabForBuilding(def)).Active;
        if (active is null || !active.IsReady || active.DefId != defId)
        {
            return false;
        }

        if (!GetVisibility(playerId).IsWholeFootprintVisible(originTile, def.Footprint) ||
            !Map.IsFootprintClear(originTile, def.Footprint))
        {
            return false;
        }

        int milliPerTile = Rules.Sim.MilliPerTile;
        for (int i = 0; i < _units.Count; i++)
        {
            var u = _units[i];
            if (u.IsDestroyed || u.IsAirborne) continue;
            Int2 uTile = u.Pos.ToTile(milliPerTile);
            if (uTile.X >= originTile.X && uTile.X < originTile.X + def.Footprint.X &&
                uTile.Y >= originTile.Y && uTile.Y < originTile.Y + def.Footprint.Y)
            {
                return false;
            }
        }

        long maxRadiusSq = (long)Rules.Sim.BuildRadiusTiles * Rules.Sim.BuildRadiusTiles;
        for (int i = 0; i < _buildings.Count; i++)
        {
            var b = _buildings[i];
            if (b.IsDestroyed || b.OwnerId != playerId || !b.Def.ProvidesBuildRadius)
            {
                continue;
            }

            if (b.MinTileDistanceSquaredToFootprint(originTile, def.Footprint) <= maxRadiusSq)
            {
                return true;
            }
        }

        return false;
    }


    /// <summary>
    /// Attaches a validated mission definition at tick 0 (after map setup) and applies its initial placements,
    /// credit overrides, building tags, and cleared player starts.
    /// </summary>
    public void AttachMission(MissionDefinition mission)
    {
        ArgumentNullException.ThrowIfNull(mission);
        if (CurrentTick != 0)
        {
            throw new InvalidOperationException("Missions can only be attached before the first simulation tick.");
        }
        if (_mission is not null)
        {
            throw new InvalidOperationException("A mission is already attached to this world.");
        }

        // Checked before anything changes, for missions that were loaded without their map.
        foreach (int playerId in mission.PlayerIds)
        {
            if (!TryGetPlayer(playerId, out _))
            {
                throw new ArgumentException($"Mission '{mission.Id}' names player {playerId}, who is not in this match.", nameof(mission));
            }
        }

        var runtime = new MissionRuntime(mission);
        runtime.RegisterInitialState(this);
        _mission = runtime;
        _visionDirty = true;
    }

    internal void RemoveAllEntitiesForPlayer(int playerId)
    {
        var player = GetPlayer(playerId);
        for (int i = _units.Count - 1; i >= 0; i--)
        {
            if (_units[i].OwnerId == playerId)
            {
                _units.RemoveAt(i);
            }
        }

        bool removedBuilding = false;
        for (int i = _buildings.Count - 1; i >= 0; i--)
        {
            var b = _buildings[i];
            if (b.OwnerId == playerId)
            {
                Map.ClearBuildingOccupancy(b.Id, b.OriginTile, b.Def.Footprint);
                _buildings.RemoveAt(i);
                removedBuilding = true;
            }
        }

        player.HasOwnedBuilding = false;
        player.HasOwnedUnit = false;
        if (removedBuilding)
        {
            PowerGrid.Recalculate(player, _buildings);
        }
        _visionDirty = true;
    }

    internal void SetPlayerCredits(int playerId, int credits)
    {
        var player = GetPlayer(playerId);
        player.Credits = credits < 0 ? 0 : credits;
    }

    internal void SetMatchEnded(int? winnerPlayerId, int endedAtTick)
    {
        if (Match.Phase == MatchPhase.Ended) return;
        Match.Phase = MatchPhase.Ended;
        Match.WinnerPlayerId = winnerPlayerId;
        Match.EndedAtTick = endedAtTick;
    }

    public void EnqueueCommand(ISimCommand command)
    {
        CommandQueue.Enqueue(command);
    }

    public bool CanAcceptConcession(int receiver, int opponent)
        => receiver != opponent && _players.TryGetValue(receiver, out var winner) &&
           !winner.IsDefeated && (winner.HasOwnedBuilding || winner.HasOwnedUnit) &&
           _concession.TryGetValue(opponent, out var offer) && offer.Ready &&
           ConcessionEligibility.HasNoRecovery(this, opponent);

    public void Step()
    {
        _lastTickAttacks.Clear();
        _lastTickExplosions.Clear();
        _lastTickDestructions.Clear();

        EnsureVisionCurrent();
        _hasStepped = true;

        _tickCommands.Clear();
        CommandQueue.DrainInto(_tickCommands);

        AcceptConcessionCommand? accepted = null;
        foreach (var cmd in _tickCommands)
        {
            _commandsProcessedCount++;
            if (cmd is AcceptConcessionCommand concession)
            {
                if (accepted is null && CanAcceptConcession(concession.PlayerId, concession.OpponentPlayerId))
                    accepted = concession;
            }
            else ExecuteCommand(cmd);
        }

        AdvanceGroundOrders();

        for (int i = 0; i < _units.Count; i++)
        {
            var unit = _units[i];
            unit.PrevPos = unit.Pos;
            unit.PrevHeading = unit.Heading;
            if (unit.Combat is { } combat)
            {
                combat.PrevAimHeading = combat.AimHeading;
            }
            if (unit.Aircraft is { } aircraft)
            {
                aircraft.PrevAltitudeMilli = aircraft.AltitudeMilli;
            }
        }

        for (int i = 0; i < _orderedPlayers.Count; i++)
        {
            var player = _orderedPlayers[i];
            for (int q = 0; q < player.Queues.Count; q++)
            {
                player.Queues[q].Step(player, Rules, _buildings, TryDeliverUnit);
            }
            BaseManagement.StepRepairs(player, _buildings, Rules);
        }

        for (int i = 0; i < _units.Count; i++)
        {
            var unit = _units[i];
            if (unit.IsDestroyed) continue;

            if (unit.Harvester is not null && TryGetPlayer(unit.OwnerId, out var owner) && owner is not null)
            {
                HarvesterAgent.Step(
                    unit, owner, _buildings, Map, _mapByPlayer[unit.OwnerId], _pathfinder, Rules, _scratchWaypoints);
            }
        }

        EnsureVisionCurrent();

        _spatialHash.Rebuild(_units);

        int milliPerTile = Rules.Sim.MilliPerTile;
        CombatSystem.StepCombat(
            _units, _buildings, _mapByPlayer, _visibilityByPlayer, _pathfinder, milliPerTile, _scratchWaypoints,
            _lastTickAttacks, _spatialHash, _scratchNeighbors);

        for (int i = 0; i < _orderedPlayers.Count; i++)
        {
            var player = _orderedPlayers[i];
            TurretSystem.StepTurrets(
                player, _buildings, _units, milliPerTile, _lastTickAttacks,
                _spatialHash, _scratchNeighbors, _visibilityByPlayer[player.PlayerId]);
        }

        for (int i = 0; i < _units.Count; i++)
        {
            UnitMover.StepUnit(
                _units[i], Map, _mapByPlayer[_units[i].OwnerId], _pathfinder, milliPerTile, _scratchWaypoints,
                _units, _spatialHash, _scratchNeighbors, CurrentTick);
            UnitMover.UpdateHeading(_units[i]);
        }

        AircraftSystem.Step(_units, _buildings, milliPerTile, CurrentTick, _allocateEntityId, _bombs);
        BombSystem.Step(_bombs, _units, _buildings, milliPerTile, CurrentTick, _lastTickExplosions);

        UnitMover.ResolveCollisions(_units, Map, milliPerTile, _spatialHash, _scratchNeighbors);

        SweepDestroyedEntities();

        if (_mission is not null)
        {
            _mission.Step(this, CurrentTick + 1);
            if (_mission.Definition.UseStandardMatchEnd &&
                MatchSystem.Evaluate(Match, _orderedPlayers, _buildings, _units, Rules.Match.DefeatCondition, CurrentTick))
            {
                SweepDestroyedEntities();
            }
        }
        else if (MatchSystem.Evaluate(Match, _orderedPlayers, _buildings, _units, Rules.Match.DefeatCondition, CurrentTick))
        {
            // Defeat destroys the loser's leftover units.
            SweepDestroyedEntities();
        }

        // Natural victory/defeat wins any simultaneous race; recheck the
        // offer after production, combat and destruction on the acceptance tick.
        if (accepted is { } decision && CanAcceptConcession(decision.PlayerId, decision.OpponentPlayerId))
        {
            GetPlayer(decision.OpponentPlayerId).IsDefeated = true;
            Match.ConcededPlayerId = decision.OpponentPlayerId;
            SetMatchEnded(decision.PlayerId, CurrentTick);
        }

        RefreshVision();
        CombatSystem.TrackTargets(_units, _lastTickDestructions, _visibilityByPlayer, Map, milliPerTile);
        AircraftSystem.TrackTargets(_units, _lastTickDestructions, _visibilityByPlayer, milliPerTile);

        CurrentTick++;
        // Derived from completed ticks, reconstructed by ordinary replay;
        // never mixed into the historical hash and never commands on decline.
        foreach (var witness in _concession.Values) witness.Observe(this);
    }

    private bool TryDeliverUnit(int playerId, string unitDefId, BuildingEntity producer)
    {
        if (producer.Def.IsAirfield)
        {
            var airfield = AircraftSystem.FindAirfieldWithFreePad(playerId, producer, _buildings, _units);
            if (airfield is null || AircraftSystem.HasHomelessJet(playerId, _units, _buildings))
            {
                return false;
            }
            SpawnUnit(playerId, unitDefId, airfield.OriginTile, airfield);
            return true;
        }

        Int2 spawnTile = Map.FindNearestPassableTile(producer.RallyTile) ?? producer.RallyTile;
        var unit = SpawnUnitDirect(playerId, unitDefId, spawnTile);

        if (producer.RallyPoint is { } rallyPoint)
        {
            CombatSystem.SendToRallyPoint(
                unit, rallyPoint, _units, _mapByPlayer[playerId], _visibilityByPlayer[playerId], _pathfinder, Rules.Sim.MilliPerTile, _scratchWaypoints);
        }
        return true;
    }

    private void SweepDestroyedEntities()
    {
        for (int i = _units.Count - 1; i >= 0; i--)
        {
            var u = _units[i];
            if (u.IsDestroyed)
            {
                _lastTickDestructions.Add(new DestructionEventSnapshot(
                    u.Id, u.OwnerId, u.DefId, IsBuilding: false, u.Pos, u.Pos.ToTile(Rules.Sim.MilliPerTile),
                    u.Aircraft?.AltitudeMilli ?? 0, u.Heading, u.Combat?.AimHeading ?? u.Heading));
                _units.RemoveAt(i);
            }
        }

        bool anyBuildingDestroyed = false;
        for (int i = _buildings.Count - 1; i >= 0; i--)
        {
            var b = _buildings[i];
            if (b.IsDestroyed)
            {
                if (!b.IsSold)
                {
                    _lastTickDestructions.Add(new DestructionEventSnapshot(
                        b.Id, b.OwnerId, b.DefId, IsBuilding: true, b.CenterPos(Rules.Sim.MilliPerTile), b.OriginTile,
                        0, Heading.South, b.AimHeading));
                }
                Map.ClearBuildingOccupancy(b.Id, b.OriginTile, b.Def.Footprint);
                _buildings.RemoveAt(i);
                anyBuildingDestroyed = true;
            }
        }

        if (anyBuildingDestroyed)
        {
            for (int i = 0; i < _orderedPlayers.Count; i++)
            {
                var p = _orderedPlayers[i];
                PowerGrid.Recalculate(p, _buildings);
                for (int q = 0; q < p.Queues.Count; q++)
                {
                    p.Queues[q].ValidateAfterLoss(p, Rules, _buildings);
                }
            }
        }
    }

    private void ExecuteCommand(ISimCommand command)
    {
        if (!TryGetPlayer(command.PlayerId, out var player) || player is null || player.IsDefeated)
        {
            return;
        }

        switch (command)
        {
            case QueueBuildCommand q:
                HandleQueueBuild(player, q);
                break;

            case CancelBuildCommand c:
                HandleCancelBuild(player, c);
                break;

            case PlaceBuildingCommand p:
                HandlePlaceBuilding(player, p);
                break;

            case MoveUnitsCommand m:
                ClearGroundOrders(m.PlayerId, m.UnitIds);
                CombatSystem.IssueMoveOrder(
                    m.PlayerId, m.UnitIds, m.TargetTile, attackMove: false,
                    _units, _mapByPlayer[player.PlayerId], _pathfinder, Rules.Sim.MilliPerTile, _scratchWaypoints);
                break;

            case AttackMoveCommand am:
                ClearGroundOrders(am.PlayerId, am.UnitIds);
                CombatSystem.IssueMoveOrder(
                    am.PlayerId, am.UnitIds, am.TargetTile, attackMove: true,
                    _units, _mapByPlayer[player.PlayerId], _pathfinder, Rules.Sim.MilliPerTile, _scratchWaypoints);
                break;

            case IQueuedGroundCommand queued:
                EnqueueGroundOrder(queued);
                break;

            case AirStrikeCommand strike:
                if (Map.InBounds(strike.TargetTile))
                {
                    AircraftSystem.AssignStrike(
                        CombatSystem.CollectOwnedUnits(strike.PlayerId, strike.UnitIds, _units),
                        StrikeOrder.At(MilliPos.FromTileCenter(strike.TargetTile, Rules.Sim.MilliPerTile)));
                }
                break;

            case StopCommand s:
                ClearGroundOrders(s.PlayerId, s.UnitIds);
                CombatSystem.IssueStopCommand(s, _units);
                break;

            case SellBuildingCommand sell:
                if (FindOwnedBuilding(player, sell.BuildingId) is { } toSell)
                {
                    BaseManagement.Sell(player, toSell, Rules);
                    _visionDirty = true;
                }
                break;

            case RepairBuildingCommand repair:
                if (FindOwnedBuilding(player, repair.BuildingId) is { } toRepair)
                {
                    BaseManagement.ToggleRepair(toRepair);
                }
                break;

            case SetRallyPointCommand rally:
                if (FindOwnedBuilding(player, rally.BuildingId) is { } rallyBuilding)
                {
                    BaseManagement.SetRallyPoint(rallyBuilding, rally.TargetTile, Map);
                }
                break;

            case SetPrimaryBuildingCommand primary:
                if (FindOwnedBuilding(player, primary.BuildingId) is { } newPrimary)
                {
                    BaseManagement.SetPrimary(newPrimary, _buildings);
                }
                break;

            case UpgradeTierCommand upgrade:
                ITierable? entity = GetUnit(upgrade.EntityId);
                entity ??= GetBuilding(upgrade.EntityId);
                if (entity is not null && entity.OwnerId == player.PlayerId)
                {
                    TierSystem.TryBeginUpgrade(player, entity);
                }
                break;

            case AttackTargetCommand a:
                ClearGroundOrders(a.PlayerId, a.UnitIds);
                CombatSystem.IssueAttackCommand(a, _units, _buildings, Rules, Rules.Sim.MilliPerTile, _visibilityByPlayer);
                break;
        }
    }

    private void ClearGroundOrders(int playerId, IReadOnlyList<int> unitIds)
    {
        // Do not allocate or modify anything for legacy orders when their queues are empty.
        foreach (var unit in _units)
            if (unit.OwnerId == playerId && unit.PendingGroundOrders.Count != 0 && unitIds.Contains(unit.Id))
                unit.ClearGroundOrders();
    }

    private bool CanQueueAttack(UnitEntity unit, int targetId) =>
        CombatSystem.CanQueueAttack(unit, targetId, _units, _buildings, Rules, Rules.Sim.MilliPerTile,
            _visibilityByPlayer);

    private void EnqueueGroundOrder(IQueuedGroundCommand command)
    {
        var order = command switch
        {
            QueueMoveUnitsCommand move => new QueuedGroundOrder(_commandsProcessedCount, GroundOrderKind.Move, move.TargetTile, null),
            QueueAttackMoveCommand move => new QueuedGroundOrder(_commandsProcessedCount, GroundOrderKind.AttackMove, move.TargetTile, null),
            QueueAttackTargetCommand attack => new QueuedGroundOrder(_commandsProcessedCount, GroundOrderKind.Attack, null, attack.TargetEntityId),
            _ => throw new ArgumentException("Unknown queued ground command.", nameof(command))
        };
        if (order.TargetTile is { } tile && !Map.InBounds(tile))
            return;

        EnsureVisionCurrent();
        foreach (var unit in CombatSystem.CollectOwnedUnits(command.PlayerId, command.UnitIds, _units))
        {
            if (unit.Aircraft is not null || unit.Def.SpeedMilliPerTick <= 0 ||
                (order.TargetEntityId is { } target && !CanQueueAttack(unit, target)))
                continue;
            unit.EnqueueGroundOrder(order);
        }
    }

    private bool IsGroundOrderReady(UnitEntity unit) =>
        !unit.IsDestroyed && !_players[unit.OwnerId].IsDefeated &&
        unit.PendingGroundOrders.Count != 0 && !unit.HasPath &&
        unit.Combat?.TargetEntityId is null && unit.Combat?.AttackMoveGoal is null;

    private void AdvanceGroundOrders()
    {
        // Commands with the oldest ready sequence dispatch together; units arriving at different times
        // do not wait for one another. An invalid or already completed order cannot stall the next one.
        while (true)
        {
            UnitEntity? first = null;
            long sequence = long.MaxValue;
            foreach (var unit in _units)
                if (IsGroundOrderReady(unit) && unit.PendingGroundOrders[0].Sequence < sequence)
                {
                    first = unit;
                    sequence = unit.PendingGroundOrders[0].Sequence;
                }
            if (first is null) return;

            EnsureVisionCurrent();
            QueuedGroundOrder order = first.PendingGroundOrders[0];
            _readyGroundUnitIds.Clear();
            foreach (var unit in _units)
            {
                if (!IsGroundOrderReady(unit) || unit.PendingGroundOrders[0].Sequence != sequence)
                    continue;
                unit.RemoveFirstGroundOrder();
                if (order.TargetEntityId is { } target && !CanQueueAttack(unit, target))
                    continue;
                _readyGroundUnitIds.Add(unit.Id);
            }

            if (_readyGroundUnitIds.Count == 0) continue;
            if (order.TargetEntityId is { } targetId)
                CombatSystem.IssueAttackCommand(new AttackTargetCommand(first.OwnerId, _readyGroundUnitIds, targetId),
                    _units, _buildings, Rules, Rules.Sim.MilliPerTile, _visibilityByPlayer);
            else if (order.TargetTile is { } goal)
                CombatSystem.IssueMoveOrder(first.OwnerId, _readyGroundUnitIds, goal,
                    attackMove: order.Kind == GroundOrderKind.AttackMove, _units, _mapByPlayer[first.OwnerId],
                    _pathfinder, Rules.Sim.MilliPerTile, _scratchWaypoints);
        }
    }

    private BuildingEntity? FindOwnedBuilding(PlayerState player, int buildingId)
    {
        var building = GetBuilding(buildingId);
        return building is not null && !building.IsDestroyed && building.OwnerId == player.PlayerId ? building : null;
    }

    private void HandleQueueBuild(PlayerState player, QueueBuildCommand cmd)
    {
        if (Rules.TryGetBuilding(cmd.DefId, out var bDef) && bDef is not null)
        {
            if (!ProductionQueue.HasBuildRadiusProvider(player.PlayerId, _buildings) ||
                !ProductionQueue.HasPrerequisites(player.PlayerId, bDef.Prerequisites, _buildings))
            {
                return;
            }

            player.GetQueue(ProductionQueue.TabForBuilding(bDef)).TryEnqueue(cmd.DefId, bDef.Cost, bDef.BuildTicks);
            return;
        }

        if (Rules.TryGetUnit(cmd.DefId, out var uDef) && uDef is not null)
        {
            if (ProductionQueue.FindProducerBuilding(player.PlayerId, uDef.Category, _buildings) is null ||
                !ProductionQueue.HasPrerequisites(player.PlayerId, uDef.Prerequisites, _buildings))
            {
                return;
            }

            // Every aircraft needs a pad of its own, counting the ones still being built.
            if (uDef.Aircraft is not null &&
                AircraftSystem.CountAircraft(player.PlayerId, _units) + player.AircraftQueue.Count >=
                AircraftSystem.CountPads(player.PlayerId, _buildings))
            {
                return;
            }

            player.GetQueue(ProductionQueue.TabForUnitCategory(uDef.Category)).TryEnqueue(cmd.DefId, uDef.Cost, uDef.BuildTicks);
        }
    }

    private void HandleCancelBuild(PlayerState player, CancelBuildCommand cmd)
    {
        if (Rules.TryGetBuilding(cmd.DefId, out var bDef) && bDef is not null)
        {
            player.GetQueue(ProductionQueue.TabForBuilding(bDef)).TryCancel(cmd.DefId, player, Rules);
        }
        else if (Rules.TryGetUnit(cmd.DefId, out var uDef) && uDef is not null)
        {
            player.GetQueue(ProductionQueue.TabForUnitCategory(uDef.Category)).TryCancel(cmd.DefId, player, Rules);
        }
    }

    private void HandlePlaceBuilding(PlayerState player, PlaceBuildingCommand cmd)
    {
        if (!CanPlaceBuilding(player.PlayerId, cmd.DefId, cmd.OriginTile))
        {
            return;
        }

        player.GetQueue(ProductionQueue.TabForBuilding(Rules.GetBuilding(cmd.DefId))).ConsumeReadyBuilding(Rules);
        SpawnBuildingDirect(player.PlayerId, cmd.DefId, cmd.OriginTile);
    }

    /// <summary>
    /// Builds an immutable omniscient read-only snapshot of the current simulation state.
    /// </summary>
    public SimSnapshot CreateSnapshot()
    {
        var playerSnapshots = new List<PlayerSnapshot>(_orderedPlayers.Count);
        for (int i = 0; i < _orderedPlayers.Count; i++)
        {
            playerSnapshots.Add(CreateFullPlayerSnapshot(_orderedPlayers[i]));
        }

        var buildingSnapshots = new List<BuildingSnapshot>(_buildings.Count);
        for (int i = 0; i < _buildings.Count; i++)
        {
            buildingSnapshots.Add(CreateFullBuildingSnapshot(_buildings[i]));
        }

        var unitSnapshots = new List<UnitSnapshot>(_units.Count);
        for (int i = 0; i < _units.Count; i++)
        {
            unitSnapshots.Add(CreateFullUnitSnapshot(_units[i]));
        }

        var oreTiles = new List<OreTileSnapshot>();
        for (int y = 0; y < Map.Height; y++)
        {
            for (int x = 0; x < Map.Width; x++)
            {
                var tile = new Int2(x, y);
                int amount = Map.GetOre(tile);
                if (amount > 0)
                {
                    oreTiles.Add(new OreTileSnapshot(tile, amount, Map.MaxOrePerTile));
                }
            }
        }

        return new SimSnapshot(
            CurrentTick,
            Map.Width,
            Map.Height,
            Rules.Sim.MilliPerTile,
            Rules.Sim.BuildRadiusTiles,
            playerSnapshots,
            buildingSnapshots,
            unitSnapshots,
            oreTiles,
            _lastTickAttacks.ToArray(),
            _bombs.ConvertAll(CreateBombSnapshot),
            _lastTickExplosions.ToArray(),
            _lastTickDestructions.ToArray(),
            new MatchSnapshot(Match.Phase, Match.WinnerPlayerId, Match.EndedAtTick, Match.ConcededPlayerId),
            Mission: _mission?.CreateSnapshot(this, MissionRuntime.HumanPlayerId));
    }

    /// <summary>
    /// Builds an immutable fog-filtered snapshot for <paramref name="viewerPlayerId"/> without leaking
    /// hidden enemy units, unexplored ore, unseen attacks, or enemy economic/production internals.
    /// </summary>
    public SimSnapshot CreateSnapshotForPlayer(int viewerPlayerId)
    {
        _ = GetPlayer(viewerPlayerId);
        EnsureVisionCurrent();
        var viewerGrid = _visibilityByPlayer[viewerPlayerId];
        var viewerMap = _mapByPlayer[viewerPlayerId];
        int milliPerTile = Rules.Sim.MilliPerTile;

        var playerSnapshots = new List<PlayerSnapshot>(_orderedPlayers.Count);
        for (int i = 0; i < _orderedPlayers.Count; i++)
        {
            var p = _orderedPlayers[i];
            playerSnapshots.Add(p.PlayerId == viewerPlayerId
                ? CreateFullPlayerSnapshot(p)
                : CreateRedactedPlayerSnapshot(p));
        }

        var buildingSnapshots = new List<BuildingSnapshot>(_buildings.Count + viewerGrid.RememberedBuildings.Count);
        var visibleEnemyBuildingIds = new HashSet<int>();
        for (int i = 0; i < _buildings.Count; i++)
        {
            var b = _buildings[i];
            if (b.OwnerId == viewerPlayerId)
            {
                buildingSnapshots.Add(CreateFullBuildingSnapshot(b));
            }
            else if (VisionSystem.IsBuildingVisibleTo(viewerPlayerId, viewerGrid, b))
            {
                visibleEnemyBuildingIds.Add(b.Id);
                buildingSnapshots.Add(new BuildingSnapshot(
                    b.Id,
                    b.OwnerId,
                    b.DefId,
                    b.OriginTile,
                    b.Def.Footprint,
                    b.Hp,
                    b.MaxHp,
                    b.Def.ProvidesBuildRadius,
                    IsRepairing: false,
                    IsRepairPausedNoCredits: false,
                    IsProducer: b.Def.ProducesCategory is not null,
                    IsPrimary: false,
                    RallyPoint: null,
                    IsArmed: b.Def.IsArmed,
                    IsWeaponOnline: false,
                    TargetEntityId: null,
                    AimHeading: b.AimHeading,
                    IsRemembered: false));
            }
        }

        var remembered = viewerGrid.RememberedBuildings;
        for (int i = 0; i < remembered.Count; i++)
        {
            var r = remembered[i];
            if (!visibleEnemyBuildingIds.Contains(r.Id))
            {
                buildingSnapshots.Add(new BuildingSnapshot(
                    r.Id,
                    r.OwnerId,
                    r.DefId,
                    r.OriginTile,
                    r.Footprint,
                    r.Hp,
                    r.MaxHp,
                    r.ProvidesBuildRadius,
                    IsRepairing: false,
                    IsRepairPausedNoCredits: false,
                    IsProducer: r.IsProducer,
                    IsPrimary: false,
                    RallyPoint: null,
                    IsArmed: r.IsArmed,
                    IsWeaponOnline: false,
                    TargetEntityId: null,
                    AimHeading: Heading.South,
                    IsRemembered: true));
            }
        }

        var unitSnapshots = new List<UnitSnapshot>(_units.Count);
        for (int i = 0; i < _units.Count; i++)
        {
            var u = _units[i];
            if (u.OwnerId == viewerPlayerId)
            {
                unitSnapshots.Add(CreateFullUnitSnapshot(u));
            }
            else if (VisionSystem.IsUnitVisibleTo(viewerPlayerId, viewerGrid, u, milliPerTile))
            {
                unitSnapshots.Add(new UnitSnapshot(
                    u.Id,
                    u.OwnerId,
                    u.DefId,
                    u.PrevPos,
                    u.Pos,
                    u.Hp,
                    u.MaxHp,
                    u.Harvester?.State,
                    u.Harvester?.Cargo ?? 0,
                    u.Def.CarryCapacity,
                    TargetEntityId: null,
                    AttackMoveGoal: null,
                    u.PrevHeading,
                    u.Heading,
                    u.Combat?.PrevAimHeading,
                    u.Combat?.AimHeading,
                    u.Aircraft?.PrevAltitudeMilli ?? 0,
                    u.Aircraft?.AltitudeMilli ?? 0,
                    Aircraft: null));
            }
        }

        var oreTiles = new List<OreTileSnapshot>();
        for (int y = 0; y < Map.Height; y++)
        {
            for (int x = 0; x < Map.Width; x++)
            {
                var tile = new Int2(x, y);
                int amount = viewerMap.GetOre(tile);
                if (amount > 0)
                {
                    oreTiles.Add(new OreTileSnapshot(tile, amount, Map.MaxOrePerTile));
                }
            }
        }

        var visibleAttacks = new List<AttackEventSnapshot>(_lastTickAttacks.Count);
        for (int i = 0; i < _lastTickAttacks.Count; i++)
        {
            var atk = _lastTickAttacks[i];
            bool isFromKnown = atk.AttackerOwnerId == viewerPlayerId ||
                               viewerGrid.IsVisible(atk.FromPos.ToTile(milliPerTile));
            bool isToKnown = atk.AttackerOwnerId == viewerPlayerId || atk.TargetOwnerId == viewerPlayerId ||
                             viewerGrid.IsAirspaceVisible(atk.ToPos.ToTile(milliPerTile));
            if (isFromKnown && isToKnown)
            {
                visibleAttacks.Add(atk);
            }
            else if (isToKnown)
            {
                visibleAttacks.Add(atk with { AttackerId = 0, AttackerOwnerId = 0, FromPos = atk.ToPos, IsFromHidden = true });
            }
            else if (isFromKnown)
            {
                visibleAttacks.Add(atk with
                {
                    ToPos = atk.FromPos, ToAltitudeMilli = 0, Damage = 0, TargetOwnerId = 0, IsToHidden = true
                });
            }
        }

        var visibleBombs = new List<BombSnapshot>(_bombs.Count);
        for (int i = 0; i < _bombs.Count; i++)
        {
            var bomb = CreateBombSnapshot(_bombs[i]);
            if (bomb.OwnerId == viewerPlayerId || viewerGrid.IsAirspaceVisible(bomb.Pos.ToTile(milliPerTile)))
            {
                visibleBombs.Add(bomb);
            }
        }

        // A blast that hurts the viewer is reported even when it went off out of sight, behind a cliff for example.
        var visibleExplosions = _lastTickExplosions
            .FindAll(e => e.OwnerId == viewerPlayerId || e.HurtPlayerIds.Contains(viewerPlayerId) ||
                          viewerGrid.IsAirspaceVisible(e.Pos.ToTile(milliPerTile)))
            .ConvertAll(e => e with { HurtPlayerIds = Array.Empty<int>() });
        var visibleDestructions = _lastTickDestructions.FindAll(d =>
            d.OwnerId == viewerPlayerId ||
            (d.IsBuilding ? viewerGrid.IsFootprintVisible(d.OriginTile, Rules.GetBuilding(d.DefId).Footprint)
                : viewerGrid.IsAirspaceVisible(d.Pos.ToTile(milliPerTile))));

        var visibility = new VisibilitySnapshot(Map.Width, Map.Height, viewerGrid.CopyStates());

        return new SimSnapshot(
            CurrentTick,
            Map.Width,
            Map.Height,
            milliPerTile,
            Rules.Sim.BuildRadiusTiles,
            playerSnapshots,
            buildingSnapshots,
            unitSnapshots,
            oreTiles,
            visibleAttacks,
            visibleBombs,
            visibleExplosions,
            visibleDestructions,
            new MatchSnapshot(Match.Phase, Match.WinnerPlayerId, Match.EndedAtTick, Match.ConcededPlayerId),
            viewerPlayerId,
            visibility,
            _mission?.CreateSnapshot(this, viewerPlayerId));
    }

    private PlayerSnapshot CreateFullPlayerSnapshot(PlayerState p)
    {
        var availableBuildings = new List<TechItemSnapshot>();
        bool hasBuildRadius = ProductionQueue.HasBuildRadiusProvider(p.PlayerId, _buildings);
        foreach (string id in Rules.BuildingIds)
        {
            var def = Rules.GetBuilding(id);
            if (def.ProvidesBuildRadius) continue;
            bool unlocked = hasBuildRadius && ProductionQueue.HasPrerequisites(p.PlayerId, def.Prerequisites, _buildings);
            availableBuildings.Add(new TechItemSnapshot(id, def.DisplayName, def.Cost, def.Power, unlocked,
                ProductionQueue.TabForBuilding(def)));
        }

        var availableUnits = new List<TechItemSnapshot>();
        foreach (string id in Rules.UnitIds)
        {
            var def = Rules.GetUnit(id);
            bool hasProducer = ProductionQueue.FindProducerBuilding(p.PlayerId, def.Category, _buildings) is not null;
            bool unlocked = hasProducer && ProductionQueue.HasPrerequisites(p.PlayerId, def.Prerequisites, _buildings);
            availableUnits.Add(new TechItemSnapshot(id, def.DisplayName, def.Cost, 0, unlocked,
                ProductionQueue.TabForUnitCategory(def.Category)));
        }

        return new PlayerSnapshot(
            p.PlayerId,
            p.Credits,
            p.PowerProduced,
            p.PowerConsumed,
            p.IsLowPower,
            SnapshotQueue(p.BuildingQueue),
            SnapshotQueue(p.VehicleQueue),
            availableBuildings,
            availableUnits,
            SnapshotQueue(p.InfantryQueue),
            p.IsDefeated,
            SnapshotQueue(p.DefenseQueue),
            SnapshotQueue(p.AircraftQueue),
            AircraftSystem.CountAircraft(p.PlayerId, _units),
            AircraftSystem.CountPads(p.PlayerId, _buildings));
    }

    private static PlayerSnapshot CreateRedactedPlayerSnapshot(PlayerState p) =>
        new(
            p.PlayerId,
            0,
            0,
            0,
            false,
            EmptyQueueSnapshot(ProductionTab.Buildings),
            EmptyQueueSnapshot(ProductionTab.Vehicles),
            Array.Empty<TechItemSnapshot>(),
            Array.Empty<TechItemSnapshot>(),
            EmptyQueueSnapshot(ProductionTab.Infantry),
            p.IsDefeated,
            EmptyQueueSnapshot(ProductionTab.Defenses),
            EmptyQueueSnapshot(ProductionTab.Aircraft),
            0,
            0);

    private static ProductionQueueSnapshot EmptyQueueSnapshot(ProductionTab tab) =>
        new(tab, null, 0, 0, false, false, Array.Empty<string>());

    private BuildingSnapshot CreateFullBuildingSnapshot(BuildingEntity b) =>
        new(
            b.Id,
            b.OwnerId,
            b.DefId,
            b.OriginTile,
            b.Def.Footprint,
            b.Hp,
            b.MaxHp,
            b.Def.ProvidesBuildRadius,
            b.IsRepairing,
            b.IsRepairPausedNoCredits,
            b.Def.ProducesCategory is not null,
            b.IsPrimary,
            b.RallyPoint,
            b.Def.IsArmed,
            b.Def.IsArmed && TurretSystem.IsOnline(b, GetPlayer(b.OwnerId)),
            b.TargetEntityId,
            b.AimHeading);

    private static UnitSnapshot CreateFullUnitSnapshot(UnitEntity u) =>
        new(
            u.Id,
            u.OwnerId,
            u.DefId,
            u.PrevPos,
            u.Pos,
            u.Hp,
            u.MaxHp,
            u.Harvester?.State,
            u.Harvester?.Cargo ?? 0,
            u.Def.CarryCapacity,
            u.Combat?.TargetEntityId,
            u.Combat?.AttackMoveGoal,
            u.PrevHeading,
            u.Heading,
            u.Combat?.PrevAimHeading,
            u.Combat?.AimHeading,
            u.Aircraft?.PrevAltitudeMilli ?? 0,
            u.Aircraft?.AltitudeMilli ?? 0,
            u.Aircraft is { } a
                ? new AircraftSnapshot(
                    a.Phase, a.Ammo, u.Def.Aircraft!.MaxAmmo, a.HomeAirfieldId is not null, a.Strike?.Aim, a.Strike?.TargetId)
                : null,
            u.PendingGroundOrders.Count == 0 ? null : Array.AsReadOnly(u.PendingGroundOrders.Select(o =>
                new QueuedGroundOrderSnapshot(o.Kind, o.TargetTile, o.TargetEntityId, o.Sequence)).ToArray()),
            u.PendingGroundOrders.Count == 0 ? null : u.PathGoalTile);

    private BombSnapshot CreateBombSnapshot(BombEntity bomb)
    {
        int fallen = CurrentTick - 1 - bomb.ReleasedAtTick;
        var (prevPos, prevAltitude) = bomb.At(fallen - 1);
        var (pos, altitude) = bomb.At(fallen);
        return new BombSnapshot(bomb.Id, bomb.OwnerId, prevPos, pos, prevAltitude, altitude);
    }

    private static ProductionQueueSnapshot SnapshotQueue(ProductionQueue q)
    {
        if (q.Active is null)
        {
            return new ProductionQueueSnapshot(q.Tab, null, 0, 0, false, false, q.QueuedDefIds.ToArray());
        }

        return new ProductionQueueSnapshot(
            q.Tab,
            q.Active.DefId,
            q.Active.ProgressPct,
            q.Active.SpentCredits,
            q.Active.IsReady,
            q.Active.IsPausedNoCredits,
            q.QueuedDefIds.ToArray(),
            q.Active.IsWaitingForPad);
    }

    /// <summary>
    /// Computes an exact cross-process deterministic FNV-1a 64-bit hash of simulation state.
    /// </summary>
    public ulong ComputeStateHash()
    {
        EnsureVisionCurrent();

        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;

        ulong hash = offsetBasis;

        static ulong MixInt(ulong h, int v)
        {
            uint u = unchecked((uint)v);
            for (int i = 0; i < 4; i++)
            {
                h ^= (byte)(u >> (i * 8));
                h *= prime;
            }
            return h;
        }

        static ulong MixLong(ulong h, long v)
        {
            ulong u = unchecked((ulong)v);
            for (int i = 0; i < 8; i++)
            {
                h ^= (byte)(u >> (i * 8));
                h *= prime;
            }
            return h;
        }

        static ulong MixString(ulong h, string s)
        {
            h = MixInt(h, s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                h = MixInt(h, s[i]);
            }
            return h;
        }

        static ulong MixTile(ulong h, Int2? tile)
        {
            h = MixInt(h, tile.HasValue ? 1 : 0);
            return tile is { } t ? MixInt(MixInt(h, t.X), t.Y) : h;
        }

        static ulong MixPos(ulong h, MilliPos pos) => MixInt(MixInt(h, pos.X), pos.Y);

        static ulong MixHeading(ulong h, Heading heading) => MixInt(MixInt(h, heading.X), heading.Y);

        static ulong MixAircraft(ulong h, AircraftState a)
        {
            h = MixInt(h, (int)a.Phase);
            h = MixInt(h, a.AltitudeMilli);
            h = MixInt(h, a.SpeedMilli);
            h = MixPos(h, a.HoverVelocity);
            h = MixInt(h, a.Ammo);
            h = MixInt(h, a.RearmTicks);
            h = MixInt(h, a.LaunchDelayTicks);
            h = MixInt(h, a.BombCooldownTicks);
            h = MixInt(h, a.HomeAirfieldId ?? -1);
            h = MixInt(h, a.PadIndex);
            h = MixPos(h, a.HomePos);
            h = MixInt(h, a.HomelessTicks);
            h = MixInt(h, a.Strike.HasValue ? 1 : 0);
            if (a.Strike is { } s)
            {
                h = MixInt(h, s.TargetId ?? -1);
                h = MixInt(h, s.TargetIsBuilding ? 1 : 0);
                h = MixPos(h, s.TargetPos);
                h = MixPos(h, s.Aim);
                h = MixInt(h, s.IsTargetLost ? 1 : 0);
                h = MixInt(h, s.ChaseTicks);
            }
            return h;
        }

        static ulong MixQueue(ulong h, ProductionQueue q)
        {
            if (q.Active is null)
            {
                h = MixInt(h, 0);
            }
            else
            {
                h = MixInt(h, 1);
                h = MixString(h, q.Active.DefId);
                h = MixInt(h, q.Active.Progress);
                h = MixInt(h, q.Active.SpentCredits);
                h = MixInt(h, q.Active.IsReady ? 1 : 0);
                h = MixInt(h, q.Active.IsPausedNoCredits ? 1 : 0);
                h = MixInt(h, q.Active.IsWaitingForPad ? 1 : 0);
            }
            h = MixInt(h, q.QueuedDefIds.Count);
            for (int i = 0; i < q.QueuedDefIds.Count; i++)
            {
                h = MixString(h, q.QueuedDefIds[i]);
            }
            return h;
        }

        hash = MixInt(hash, CurrentTick);
        hash = MixLong(hash, unchecked((long)Rng.State));
        hash = MixLong(hash, _commandsProcessedCount);

        foreach (var player in _orderedPlayers)
        {
            hash = MixInt(hash, player.PlayerId);
            hash = MixInt(hash, player.EntitiesCreated);
            hash = MixInt(hash, player.Credits);
            hash = MixInt(hash, player.PowerProduced);
            hash = MixInt(hash, player.PowerConsumed);
            for (int q = 0; q < player.Queues.Count; q++)
            {
                hash = MixQueue(hash, player.Queues[q]);
            }
            hash = MixInt(hash, player.IsDefeated ? 1 : 0);
            hash = MixInt(hash, player.HasOwnedBuilding ? 1 : 0);
            hash = MixInt(hash, player.HasOwnedUnit ? 1 : 0);

            var grid = _visibilityByPlayer[player.PlayerId];
            var states = grid.RawStates;
            for (int i = 0; i < states.Length; i++)
            {
                hash ^= states[i];
                hash *= prime;
            }

            foreach (int ore in _mapByPlayer[player.PlayerId].RawOre)
            {
                hash = MixInt(hash, ore);
            }

            var remembered = grid.RememberedBuildings;
            hash = MixInt(hash, remembered.Count);
            for (int i = 0; i < remembered.Count; i++)
            {
                var r = remembered[i];
                hash = MixInt(hash, r.Id);
                hash = MixInt(hash, r.OwnerId);
                hash = MixString(hash, r.DefId);
                hash = MixInt(hash, r.OriginTile.X);
                hash = MixInt(hash, r.OriginTile.Y);
                hash = MixInt(hash, r.Footprint.X);
                hash = MixInt(hash, r.Footprint.Y);
                hash = MixInt(hash, r.Hp);
                hash = MixInt(hash, r.MaxHp);
                hash = MixInt(hash, r.ProvidesBuildRadius ? 1 : 0);
                hash = MixInt(hash, r.IsProducer ? 1 : 0);
                hash = MixInt(hash, r.IsArmed ? 1 : 0);
            }
        }

        hash = MixInt(hash, (int)Match.Phase);
        hash = MixInt(hash, Match.WinnerPlayerId ?? -1);
        hash = MixInt(hash, Match.EndedAtTick ?? -1);
        if (Match.ConcededPlayerId is int conceded) hash = MixInt(hash, conceded);

        foreach (var b in _buildings)
        {
            hash = MixInt(hash, b.Id);
            hash = MixInt(hash, b.OwnerId);
            hash = MixString(hash, b.DefId);
            hash = MixInt(hash, b.OriginTile.X);
            hash = MixInt(hash, b.OriginTile.Y);
            hash = MixInt(hash, b.Hp);
            hash = MixInt(hash, b.Tier);
            hash = MixInt(hash, b.IsRepairing ? 1 : 0);
            hash = MixInt(hash, b.IsRepairPausedNoCredits ? 1 : 0);
            hash = MixInt(hash, b.RepairHpRestored);
            hash = MixInt(hash, b.RepairCreditsSpent);
            hash = MixTile(hash, b.RallyPoint);
            hash = MixInt(hash, b.IsPrimary ? 1 : 0);
            hash = MixInt(hash, b.ReloadCooldownTicks);
            hash = MixInt(hash, b.TargetEntityId ?? -1);
            hash = MixHeading(hash, b.AimHeading);
        }

        foreach (var u in _units)
        {
            hash = MixInt(hash, u.Id);
            hash = MixInt(hash, u.OwnerId);
            hash = MixString(hash, u.DefId);
            hash = MixInt(hash, u.Pos.X);
            hash = MixInt(hash, u.Pos.Y);
            hash = MixInt(hash, u.Hp);
            hash = MixInt(hash, u.Tier);
            hash = MixHeading(hash, u.Heading);
            hash = MixTile(hash, u.PathGoalTile);
            hash = MixInt(hash, u.PathAdjacentToBlockedGoal ? 1 : 0);
            hash = MixInt(hash, u.Waypoints.Count - u.WaypointIndex);
            for (int i = u.WaypointIndex; i < u.Waypoints.Count; i++)
            {
                hash = MixTile(hash, u.Waypoints[i]);
            }
            hash = MixTile(hash, u.FlowGoalTile);
            hash = MixTile(hash, u.LastSettledFlowGoal);
            hash = MixInt(hash, u.StuckTicks);
            hash = MixInt(hash, u.HasLastFlowTickPos ? 1 : 0);
            if (u.HasLastFlowTickPos)
            {
                hash = MixInt(hash, u.LastFlowTickPos.X);
                hash = MixInt(hash, u.LastFlowTickPos.Y);
            }
            if (u.Harvester is { } h)
            {
                hash = MixInt(h: hash, (int)h.State);
                hash = MixInt(h: hash, h.Cargo);
                hash = MixInt(h: hash, h.CompletedCycles);
                hash = MixInt(h: hash, h.IsHalted ? 1 : 0);
                hash = MixTile(hash, h.TargetOreTile);
                hash = MixInt(hash, h.TargetRefineryId ?? -1);
                hash = MixInt(hash, h.UnloadTicksRemaining);
            }
            if (u.Combat is { } c)
            {
                hash = MixInt(hash, c.TargetEntityId ?? -1);
                hash = MixInt(hash, c.ReloadCooldownTicks);
                hash = MixTile(hash, c.AttackMoveGoal);
                hash = MixInt(hash, c.IsAttackMovePaused ? 1 : 0);
                hash = MixInt(hash, c.AttackMoveUseFlowField ? 1 : 0);
                hash = MixTile(hash, c.LastKnownTargetTile);
                hash = MixInt(hash, c.TargetIsBuilding ? 1 : 0);
                hash = MixInt(hash, c.IsPursuingLastKnownTile ? 1 : 0);
                hash = MixInt(hash, c.IsTargetInSight ? 1 : 0);
                hash = MixInt(hash, c.AutoTargetId ?? -1);
                hash = MixInt(hash, c.RepathDelayTicks);
                hash = MixHeading(hash, c.AimHeading);
            }
            if (u.Aircraft is { } aircraft)
            {
                hash = MixAircraft(hash, aircraft);
            }
            // Omit all queue bytes for legacy/empty queues, preserving version 1/2 hashes.
            if (u.PendingGroundOrders.Count != 0)
            {
                hash = MixInt(hash, 0x514F5244);
                hash = MixInt(hash, u.PendingGroundOrders.Count);
                foreach (var order in u.PendingGroundOrders)
                {
                    hash = MixLong(hash, order.Sequence);
                    hash = MixInt(hash, (int)order.Kind);
                    hash = MixTile(hash, order.TargetTile);
                    hash = MixInt(hash, order.TargetEntityId ?? -1);
                }
            }
        }

        hash = MixInt(hash, _bombs.Count);
        foreach (var bomb in _bombs)
        {
            hash = MixInt(hash, bomb.Id);
            hash = MixInt(hash, bomb.OwnerId);
            hash = MixPos(hash, bomb.ReleasePos);
            hash = MixPos(hash, bomb.ImpactPos);
            hash = MixInt(hash, bomb.ReleaseAltitudeMilli);
            hash = MixInt(hash, bomb.ReleasedAtTick);
        }

        for (int i = 0; i < Map.Width * Map.Height; i++)
        {
            Int2 tile = Map.FromIndex(i);
            hash = MixInt(hash, Map.GetOre(tile));
            hash = MixInt(hash, Map.IsTerrainBlocked(tile) ? 1 : 0);
        }
        hash = MixInt(hash, Map.OpaqueTileCount);
        if (Map.HasOpaqueTerrain)
        {
            var opaque = Map.TerrainOpaqueSpan;
            for (int i = 0; i < opaque.Length; i++)
            {
                if (opaque[i])
                {
                    hash = MixInt(hash, i);
                }
            }
        }

        if (_mission is not null)
        {
            hash = _mission.MixIntoHash(hash, prime);
        }

        return hash;
    }
}
