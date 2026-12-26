using System.Text;
using Rts.Core.AI;
using Rts.Core.Replay;
using Rts.Core.Rules;
using Rts.Core.Simulation;
using Rts.Core.World;
using Xunit;

namespace Rts.Core.Tests;

/// <summary>
/// AG06 permanent agreement and replay-hardening regression checks:
/// cross-map/difficulty 100-tick hash repeatability with fresh seeds (never 303/404),
/// truncated replay refusal, byte-corruption refusal/detection, and other-rules refusal.
/// </summary>
public sealed class Ag06AgreementTests
{
    private static string FindDataDir()
    {
        string dir = AppContext.BaseDirectory;
        for (int i = 0; i < 8; i++)
        {
            string candidate = Path.Combine(dir, "data");
            if (File.Exists(Path.Combine(candidate, "rules.json")) && File.Exists(Path.Combine(candidate, "ai.json"))) return candidate;
            string? parent = Directory.GetParent(dir)?.FullName;
            if (parent is null) break;
            dir = parent;
        }
        throw new DirectoryNotFoundException("Could not locate data/rules.json.");
    }

    [Theory]
    [InlineData("switchyard", "easy", 10001UL)]
    [InlineData("proving_ground", "normal", 10042UL)]
    [InlineData("gridiron_basin", "brutal", 10099UL)]
    public void SkirmishMatch_RepeatsBitExact100TickHashes_AcrossIndependentRuns(string mapId, string difficulty, ulong seed)
    {
        string data = FindDataDir();
        var rules = RulesDatabase.LoadFromFile(Path.Combine(data, "rules.json"));
        var map = MapDefinition.LoadFromFile(Path.Combine(data, "maps", $"{mapId}.json"), rules);
        var profile = AiDatabase.LoadFromFile(Path.Combine(data, "ai.json")).GetProfile(difficulty);

        ulong[] RunCheckpoints()
        {
            var world = new SimWorld(rules, seed: seed, mapWidth: map.Width, mapHeight: map.Height, 1, 2);
            map.ApplyTo(world);
            var ai1 = new SkirmishAiController(1, rules, profile, unchecked(seed ^ 0xA101UL));
            var ai2 = new SkirmishAiController(2, rules, profile, unchecked(seed ^ 0xA202UL));
            var hashes = new List<ulong>(8) { world.ComputeStateHash() };
            for (int t = 1; t <= 600 && world.Match.Phase != MatchPhase.Ended; t++)
            {
                ai1.Think(world);
                ai2.Think(world);
                world.Step();
                if (world.CurrentTick % 100 == 0) hashes.Add(world.ComputeStateHash());
            }
            hashes.Add(world.ComputeStateHash());
            return hashes.ToArray();
        }

        ulong[] runA = RunCheckpoints();
        ulong[] runB = RunCheckpoints();
        Assert.Equal(runA, runB);
    }

    [Fact]
    public void TruncatedAndNulCorruptedReplays_AreRefusedWithClearValidationMessage()
    {
        string data = FindDataDir();
        var rules = RulesDatabase.LoadFromFile(Path.Combine(data, "rules.json"));
        var map = MapDefinition.LoadFromFile(Path.Combine(data, "maps", "switchyard.json"), rules);
        var profile = AiDatabase.LoadFromFile(Path.Combine(data, "ai.json")).GetProfile("normal");

        var world = new SimWorld(rules, seed: 20501UL, mapWidth: map.Width, mapHeight: map.Height, 1, 2);
        map.ApplyTo(world);
        var ai1 = new SkirmishAiController(1, rules, profile, unchecked(20501UL ^ 0xB101UL));
        var ai2 = new SkirmishAiController(2, rules, profile, unchecked(20501UL ^ 0xB202UL));
        var recorder = ReplayRecorder.ForWorld(world, 20501UL, map.Id, checkpointIntervalTicks: 100);
        for (int t = 0; t < 200; t++)
        {
            ai1.Think(world);
            ai2.Think(world);
            recorder.CaptureAndStep(world);
        }

        string validJson = recorder.Build(world).ToJson();
        int[] cutLengths = [0, 1, 8, validJson.Length / 4, validJson.Length / 2, (validJson.Length * 3) / 4, validJson.Length - 1];
        foreach (int cut in cutLengths)
        {
            var ex = Assert.Throws<ReplayValidationException>(() => ReplayData.FromJson(validJson[..cut]));
            Assert.False(string.IsNullOrWhiteSpace(ex.Message));
        }

        // Inject NUL byte inside JSON payload.
        byte[] bytes = Encoding.UTF8.GetBytes(validJson);
        bytes[validJson.Length / 3] = 0x00;
        var nulEx = Assert.Throws<ReplayValidationException>(() => ReplayData.FromJson(Encoding.UTF8.GetString(bytes)));
        Assert.False(string.IsNullOrWhiteSpace(nulEx.Message));
    }

    [Theory]
    [InlineData("\"startingCredits\": 5000", "\"startingCredits\": 4500")]
    [InlineData("\"lowPowerBuildSpeedPct\": 50", "\"lowPowerBuildSpeedPct\": 45")]
    [InlineData("\"tickRateHz\": 20", "\"tickRateHz\": 25")]
    [InlineData("\"sellRefundPct\": 50", "\"sellRefundPct\": 55")]
    public void ReplayRecordedWithOtherRules_IsRefusedByReplayPlayer(string originalToken, string modifiedToken)
    {
        string data = FindDataDir();
        string rawRules = File.ReadAllText(Path.Combine(data, "rules.json"));
        var shippedRules = RulesDatabase.LoadFromJson(rawRules);
        var otherRules = RulesDatabase.LoadFromJson(rawRules.Replace(originalToken, modifiedToken, StringComparison.Ordinal));
        var map = MapDefinition.LoadFromFile(Path.Combine(data, "maps", "switchyard.json"), otherRules);

        var world = new SimWorld(otherRules, seed: 30011UL, mapWidth: map.Width, mapHeight: map.Height, 1, 2);
        map.ApplyTo(world);
        var recorder = ReplayRecorder.ForWorld(world, 30011UL, map.Id, checkpointIntervalTicks: 50);
        for (int t = 0; t < 50; t++) recorder.CaptureAndStep(world);

        ReplayData otherReplay = ReplayData.FromJson(recorder.Build(world).ToJson());
        var ex = Assert.Throws<ReplayValidationException>(() => new ReplayPlayer(otherReplay, shippedRules));
        Assert.Contains("Rules hash mismatch", ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}
