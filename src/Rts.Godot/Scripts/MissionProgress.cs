using Godot;

namespace Rts.GodotApp;

/// <summary>
/// Persists completed campaign mission IDs in user://settings.cfg alongside display, audio, and hint settings.
/// Never introduces a new save file format and always preserves existing sections in settings.cfg.
/// </summary>
public static class MissionProgress
{
    private const string SettingsPath = "user://settings.cfg";
    private const string Section = "campaign";
    private const string CompletedKey = "completed_missions";

    public static HashSet<string> Load(string path = SettingsPath)
    {
        var completed = new HashSet<string>(StringComparer.Ordinal);
        var file = new ConfigFile();
        if (file.Load(path) != Error.Ok)
        {
            return completed;
        }

        string raw = file.GetValue(Section, CompletedKey, string.Empty).AsString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return completed;
        }

        foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.Length > 0)
            {
                completed.Add(part);
            }
        }

        return completed;
    }

    public static bool IsCompleted(string missionId, string path = SettingsPath) =>
        !string.IsNullOrWhiteSpace(missionId) && Load(path).Contains(missionId.Trim());

    public static void MarkCompleted(string missionId, string path = SettingsPath)
    {
        if (string.IsNullOrWhiteSpace(missionId))
        {
            return;
        }

        var completed = Load(path);
        if (!completed.Add(missionId.Trim()))
        {
            return;
        }

        var sorted = completed.OrderBy(id => id, StringComparer.Ordinal).ToArray();
        var file = new ConfigFile();
        file.Load(path); // Retain display, audio, and hint settings.
        file.SetValue(Section, CompletedKey, string.Join(",", sorted));
        Error error = file.Save(path);
        if (error != Error.Ok)
        {
            GD.PushWarning($"Could not save mission progress to {path}: {error}");
        }
    }
}
