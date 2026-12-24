using Godot;
using Rts.Core.AI;
using Rts.Core.Rules;
using Rts.Core.World;

namespace Rts.GodotApp;

/// <summary>Only the immutable launch choices survive a scene change, never simulation or UI state.</summary>
public sealed record SkirmishChoice(string MapId, string Difficulty);

public static class SkirmishLaunch
{
    public const string MenuScene = "res://Scenes/StartScreen.tscn";
    public const string MatchScene = "res://Scenes/Main.tscn";
    public static SkirmishChoice? Choice { get; private set; }
    public static void Select(SkirmishChoice choice) => Choice = choice;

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

    public static SkirmishChoice? ParseArguments(string[] args)
    {
        string? map = null, difficulty = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--map" || args[i] == "--difficulty")
            {
                string option = args[i];
                if (++i == args.Length || args[i].StartsWith("--", StringComparison.Ordinal))
                    throw new ArgumentException($"Missing value for {option}.");
                if (option == "--map")
                {
                    if (map is not null) throw new ArgumentException("Duplicate --map.");
                    map = args[i];
                }
                else
                {
                    if (difficulty is not null) throw new ArgumentException("Duplicate --difficulty.");
                    difficulty = args[i];
                }
            }
        }
        if (map is null && difficulty is null) return null;
        if (map is null || difficulty is null) throw new ArgumentException("Supply both --map and --difficulty.");
        return new SkirmishChoice(map, difficulty);
    }

    public static MapDefinition ResolveMap(IEnumerable<MapDefinition> maps, string id) =>
        maps.SingleOrDefault(m => m.Id == id) ?? throw new ArgumentException($"Unknown map: {id}");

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
