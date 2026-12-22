using Rts.Core.Math;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.Units;
using Rts.Core.World;

namespace Rts.Core.Tests;

internal static class TestRules
{
    private static string RulesPath => Path.Combine(AppContext.BaseDirectory, "data", "rules.json");

    public static RulesDatabase Load() => RulesDatabase.LoadFromFile(RulesPath);

    /// <summary>Loads the workspace rules with a text replacement, failing loudly if the text is not there.</summary>
    public static RulesDatabase LoadWith(string oldText, string newText)
    {
        // Git may check rules.json out with CRLF on Windows, which would hide multi-line matches.
        string json = File.ReadAllText(RulesPath).ReplaceLineEndings("\n");
        if (!json.Contains(oldText, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"rules.json does not contain '{oldText}'.");
        }
        return RulesDatabase.LoadFromJson(json.Replace(oldText, newText));
    }

    public static void Run(this SimWorld world, int ticks)
    {
        for (int i = 0; i < ticks; i++) world.Step();
    }

    /// <summary>Enqueues a command and steps the tick that executes it.</summary>
    public static void Execute(this SimWorld world, ISimCommand command)
    {
        world.EnqueueCommand(command);
        world.Step();
    }

    public static void Damage(this BuildingEntity building, int amount) => building.Hp -= amount;

    public static void Damage(this UnitEntity unit, int amount) => unit.Hp -= amount;

    /// <summary>Points a turret at a spot, so a test that is not about turning can expect a shot on the first tick.</summary>
    public static void PreAim(this UnitEntity unit, MilliPos target) =>
        unit.Combat!.AimHeading = Heading.Between(unit.Pos, target, unit.Combat.AimHeading);

    public static void Teleport(this UnitEntity unit, Int2 tile)
    {
        unit.Pos = MilliPos.FromTileCenter(tile, 1000);
        unit.PrevPos = unit.Pos;
    }
}
