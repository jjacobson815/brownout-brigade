using Godot;
using System.Globalization;
using CryptoRandom = System.Security.Cryptography.RandomNumberGenerator;
using Rts.Core.AI;
using Rts.Core.Missions;
using Rts.Core.Rules;
using Rts.Core.Replay;
using Rts.Core.World;

namespace Rts.GodotApp;

/// <summary>Only the immutable launch choices survive a scene change, never simulation or UI state.</summary>
public sealed record SkirmishChoice(
    string MapId,
    string Difficulty,
    ulong? Seed = null,
    string? MissionId = null,
    bool OpenBriefing = false);

public static class SkirmishLaunch
{
    public const string MenuScene = "res://Scenes/StartScreen.tscn";
    public const string MatchScene = "res://Scenes/Main.tscn";
    public static SkirmishChoice? Choice { get; private set; }
    private static MatchSaveSession? _restored;
    internal sealed record ReplayRequest(MatchSaveSession.ReplayPlayback Playback, MatchSaveSession Original, SkirmishChoice Choice);
    private static ReplayRequest? _replay;
    private static bool _returningResult;
    public static void Select(SkirmishChoice choice)
    {
        Choice = choice;
        _restored = null;
        _replay = null;
        _returningResult = false;
    }

    public static void SelectRestored(MatchSaveSession session)
    {
        Select(new SkirmishChoice(session.Map.Id, session.Difficulty, MissionId: session.Mission?.Id));
        _restored = session;
    }

    public static MatchSaveSession? TakeRestored()
    {
        var session = _restored;
        _restored = null;
        return session;
    }
    internal static void SelectReplay(MatchSaveSession.ReplayPlayback playback, MatchSaveSession original, SkirmishChoice choice)
    {
        Select(choice);
        _replay = new ReplayRequest(playback, original, choice);
    }

    internal static ReplayRequest? TakeReplay()
    {
        var replay = _replay;
        _replay = null;
        return replay;
    }

    internal static void SelectCompletedResult(MatchSaveSession original, SkirmishChoice choice)
    {
        Select(choice);
        _restored = original;
        _returningResult = true;
    }

    internal static bool TakeReturningResult()
    {
        bool returning = _returningResult;
        _returningResult = false;
        return returning;
    }

    private static ulong? _lastRandomSeed;

    public static ulong NewSeed()
    {
        ulong seed;
        do { seed = BitConverter.ToUInt64(CryptoRandom.GetBytes(sizeof(ulong))); }
        while (seed == 0 || seed == _lastRandomSeed);
        _lastRandomSeed = seed;
        return seed;
    }

    public static string DataDirectory()
    {
        if (!OS.HasFeature("editor"))
            return Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath()) ?? ".", "data");
        string current = ProjectSettings.GlobalizePath("res://");
        for (int i = 0; i < 6; i++)
        {
            string candidate = Path.Combine(current, "data");
            if (File.Exists(Path.Combine(candidate, "rules.json"))) return candidate;
            string? parent = Directory.GetParent(current)?.FullName;
            if (parent is null) break;
            current = parent;
        }
        throw new FileNotFoundException("Could not locate data/rules.json from Godot project path.");
    }

    public static MapDefinition[] LoadMaps(string data, RulesDatabase rules)
    {
        var maps = Directory.GetFiles(Path.Combine(data, "maps"), "*.json")
            .OrderBy(x => x, StringComparer.Ordinal)
            .Select(path => MapDefinition.LoadFromFile(path, rules)).ToArray();
        if (maps.Length == 0 || maps.Select(m => m.Id).Distinct(StringComparer.Ordinal).Count() != maps.Length)
            throw new InvalidOperationException("Map catalog is empty or has duplicate IDs.");
        if (maps.Any(m => !m.Starts.Select(s => s.PlayerId).Order().SequenceEqual(new[] { 1, 2 })))
            throw new InvalidOperationException("Skirmish maps must have exactly players 1 and 2.");
        return maps;
    }

    public static MissionDefinition[] LoadMissions(string data, RulesDatabase rules, MapDefinition[] maps)
    {
        string missionsDir = Path.Combine(data, "missions");
        if (!Directory.Exists(missionsDir))
        {
            return [];
        }

        var mapsById = maps.ToDictionary(m => m.Id, StringComparer.Ordinal);
        return MissionCatalog.LoadFromDirectory(missionsDir, rules, mapsById);
    }

    public static SkirmishChoice? ParseArguments(string[] args)
    {
        string? map = null, difficulty = null, mission = null;
        ulong? seed = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is "--map" or "--difficulty" or "--seed" or "--mission")
            {
                string option = args[i];
                if (++i == args.Length || args[i].StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException($"Missing value for {option}.");
                if (option == "--map")
                {
                    if (map is not null) throw new ArgumentException("Duplicate --map.");
                    map = args[i];
                }
                else if (option == "--difficulty")
                {
                    if (difficulty is not null) throw new ArgumentException("Duplicate --difficulty.");
                    difficulty = args[i];
                }
                else if (option == "--mission")
                {
                    if (mission is not null) throw new ArgumentException("Duplicate --mission.");
                    mission = args[i];
                }
                else
                {
                    if (seed is not null) throw new ArgumentException("Duplicate --seed.");
                    if (!ulong.TryParse(args[i], NumberStyles.None, CultureInfo.InvariantCulture, out ulong fixedSeed))
                        throw new ArgumentException("--seed must be an unsigned 64-bit integer.");
                    seed = fixedSeed;
                }
            }
        }
        if (mission is not null)
        {
            if (map is not null || difficulty is not null)
                throw new ArgumentException("Cannot combine --mission with --map or --difficulty.");
            return new SkirmishChoice(string.Empty, "normal", seed, mission);
        }
        if (map is null && difficulty is null && seed is null) return null;
        if (map is null || difficulty is null) throw new ArgumentException("Supply both --map and --difficulty.");
        return new SkirmishChoice(map, difficulty, seed);
    }

    public static MapDefinition ResolveMap(IEnumerable<MapDefinition> maps, string id) =>
        maps.SingleOrDefault(m => m.Id == id) ?? throw new ArgumentException($"Unknown map: {id}");

    public static MissionDefinition ResolveMission(IEnumerable<MissionDefinition> missions, string id) =>
        missions.SingleOrDefault(m => m.Id == id) ?? throw new ArgumentException($"Unknown mission: {id}");

    public static void ChangeScene(SceneTree tree, string path)
    {
        Input.MouseMode = Input.MouseModeEnum.Visible;
        Error result = tree.ChangeSceneToFile(path);
        if (result != Error.Ok)
        {
            GD.PushError($"Cannot open {path}: {result}");
            tree.Quit(1);
        }
    }
}
