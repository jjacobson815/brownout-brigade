using Godot;
using System.Text.Json;

namespace Rts.GodotApp;

/// <summary>Local presentation-only records. Independent of settings, saves, and the simulation.</summary>
public static class BestMatchTimes
{
    public readonly record struct Result(int? Ticks, bool NewBest);
    private const string DefaultPath = "user://best-match-times.json";
    private const int MaxBytes = 256 * 1024;

    private static string Key(SkirmishChoice choice) => choice.MissionId is { } mission
        ? "mission:" + mission : "skirmish:" + choice.MapId + ":" + choice.Difficulty;

    private static Dictionary<string, int> Load(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxBytes) return [];
            var values = JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllBytes(path));
            if (values is null || values.Any(pair => pair.Value <= 0)) return [];
            return values;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    /// <summary>A new live win can replace a strictly slower record; ties, losses and read-only views never write.</summary>
    public static Result Observe(SkirmishChoice choice, int ticks, bool liveWin, string path = DefaultPath)
    {
        path = ProjectSettings.GlobalizePath(path);
        var values = Load(path);
        string key = Key(choice);
        int? previous = values.TryGetValue(key, out int prior) ? prior : null;
        if (!liveWin || ticks <= 0 || (previous is int old && ticks >= old))
            return new(previous, false);

        values[key] = ticks;
        string temporary = path + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(values));
            File.Move(temporary, path, overwrite: true);
            return new(ticks, previous.HasValue);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning("Could not save best match time.");
            return new(previous, false);
        }
    }
}
