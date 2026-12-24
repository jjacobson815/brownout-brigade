using Rts.Core.Rules;
using Rts.Core.World;

namespace Rts.Core.Missions;

/// <summary>
/// Loads and validates all mission JSON files in a data/missions directory in deterministic order.
/// </summary>
public static class MissionCatalog
{
    public static MissionDefinition[] LoadFromDirectory(
        string missionsDirectory,
        RulesDatabase rules,
        IReadOnlyDictionary<string, MapDefinition>? mapsById = null)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (string.IsNullOrWhiteSpace(missionsDirectory) || !Directory.Exists(missionsDirectory))
        {
            throw new DirectoryNotFoundException($"Missions directory not found: '{missionsDirectory}'.");
        }

        string[] files = Directory.GetFiles(missionsDirectory, "*.json")
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();

        if (files.Length == 0)
        {
            throw new MissionValidationException($"No mission JSON files found in '{missionsDirectory}'.");
        }

        var loaded = new List<MissionDefinition>(files.Length);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < files.Length; i++)
        {
            string path = files[i];
            var mission = MissionDefinition.LoadFromFile(path, rules);
            if (!seenIds.Add(mission.Id))
            {
                throw new MissionValidationException($"Duplicate mission ID '{mission.Id}' in '{Path.GetFileName(path)}'.");
            }

            if (mapsById is not null)
            {
                if (!mapsById.TryGetValue(mission.MapId, out var map))
                {
                    throw new MissionValidationException(
                        $"Mission '{mission.Id}' references unknown map '{mission.MapId}'.");
                }
                // Re-validate tile coordinates against the referenced map's dimensions.
                mission = MissionDefinition.LoadFromFile(path, rules, map);
            }

            loaded.Add(mission);
        }

        loaded.Sort((a, b) =>
        {
            int cmp = a.Order.CompareTo(b.Order);
            return cmp != 0 ? cmp : string.CompareOrdinal(a.Id, b.Id);
        });

        return loaded.ToArray();
    }
}
