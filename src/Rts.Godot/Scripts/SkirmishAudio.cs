using Godot;

namespace Rts.GodotApp;

/// <summary>Bounded local sound playback. No scene, game-state or simulation side effects.</summary>
public partial class SkirmishAudio : Node
{
    public const int MaxVoices = 8;
    private const int CombatVoices = 6;
    private const string SettingsPath = "user://settings.cfg";
    private const string Section = "audio";
    private static readonly string[] Names =
    [
        "rifle", "rocket", "cannon", "flak", "bomb", "building_destroyed", "building_placed",
        "unit_ready", "order", "low_power", "base_attack", "victory", "defeat",
        "building_ready", "not_enough_cash", "power_restored", "mission_goal_changed", "miner_attack"
    ];

    private readonly AudioStreamPlayer[] _voices = new AudioStreamPlayer[MaxVoices];
    private readonly AudioStream[] _streams = new AudioStream[Names.Length];
    private readonly SoundRepeatGate _gate = new();
    private bool _paused;
    private bool _ducked;
    private readonly bool[] _warningVoice = new bool[MaxVoices];

    public float Volume { get; private set; } = 0.65f;
    public bool Muted { get; private set; }
    public int ActiveVoiceCount => _voices.Count(v => v is not null && v.Playing);
    public bool IsPaused => _paused;

    public override void _Ready()
    {
        (Volume, Muted) = ReadSettings();

        for (int i = 0; i < Names.Length; i++)
            _streams[i] = GD.Load<AudioStream>($"res://Assets/Sounds/{Names[i]}.wav") ??
                throw new InvalidOperationException($"Missing sound effect: {Names[i]}");

        for (int i = 0; i < _voices.Length; i++)
        {
            var voice = new AudioStreamPlayer { Name = $"Voice{i}" };
            _voices[i] = voice;
            AddChild(voice);
        }
        ApplyVolume();
    }

    public bool TryPlay(SkirmishSound sound, int tick)
    {
        if (_paused || GetTree().Paused || Muted || Volume <= 0 || !_gate.CanPlay(sound, tick)) return false;
        bool combat = sound is SkirmishSound.Rifle or SkirmishSound.Rocket or SkirmishSound.Cannon or
            SkirmishSound.Flak or SkirmishSound.Bomb or SkirmishSound.BuildingDestroyed;
        int first = combat ? 0 : CombatVoices;
        int limit = combat ? CombatVoices : MaxVoices;
        int slot = -1;
        for (int i = first; i < limit; i++)
            if (!_voices[i].Playing) { slot = i; break; }

        if (slot < 0 && sound is SkirmishSound.Victory or SkirmishSound.Defeat)
        {
            // Outcome is more important than an ordinary UI cue.
            slot = MaxVoices - 1;
            _voices[slot].Stop();
        }
        if (slot < 0) return false;

        _warningVoice[slot] = sound is SkirmishSound.BaseAttack or SkirmishSound.LowPower or
            SkirmishSound.MinerAttack or SkirmishSound.NotEnoughCash;
        var voice = _voices[slot];
        voice.Stream = _streams[(int)sound];
        voice.Play();
        UpdateDucking();
        _gate.Record(sound, tick);
        return true;
    }

    public override void _Process(double delta) => UpdateDucking();

    private void UpdateDucking()
    {
        bool warning = false;
        for (int i = CombatVoices; i < MaxVoices; i++)
            if (_warningVoice[i] && _voices[i] is not null && _voices[i].Playing)
                warning = true;
        if (warning == _ducked) return;
        _ducked = warning;
        ApplyVolume();
    }

    public override void _ExitTree()
    {
        StopAll();
        // Scene changes must not leave playback references to an old match.
        foreach (var voice in _voices)
            if (voice is not null) voice.Stream = null;
        Array.Clear(_streams);
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        if (paused) StopAll();
    }

    public void SetVolume(float volume)
    {
        if (!float.IsFinite(volume)) return;
        Volume = Mathf.Clamp(volume, 0f, 1f);
        ApplyVolume();
        SaveSettings(Volume, Muted);
    }

    public void SetMuted(bool muted)
    {
        Muted = muted;
        if (muted) StopAll();
        ApplyVolume();
        SaveSettings(Volume, Muted);
    }

    private void StopAll()
    {
        foreach (var voice in _voices)
            if (voice is not null) voice.Stop();
        Array.Clear(_warningVoice);
        UpdateDucking();
    }

    private void ApplyVolume()
    {
        // Leave headroom for several voices playing simultaneously.
        float gain = Muted ? 0f : Volume * .24f;
        for (int i = 0; i < MaxVoices; i++)
        {
            if (_voices[i] is not { } voice) continue;
            // Keep warnings at the configured gain; only combat drops 6 dB.
            float voiceGain = i < CombatVoices && _ducked ? gain * .5f : gain;
            voice.VolumeDb = voiceGain > 0 ? Mathf.LinearToDb(voiceGain) : -80f;
        }
    }

    public static (float Volume, bool Muted) ReadSettings()
    {
        using var settings = new ConfigFile();
        if (settings.Load(SettingsPath) != Error.Ok) return (.65f, false);
        float saved = (float)settings.GetValue(Section, "volume", .65f).AsDouble();
        return (float.IsFinite(saved) ? Mathf.Clamp(saved, 0f, 1f) : .65f,
            settings.GetValue(Section, "muted", false).AsBool());
    }

    public static void SaveSettings(float volume, bool muted)
    {
        using var settings = new ConfigFile();
        settings.Load(SettingsPath); // Preserve the display and interface settings.
        settings.SetValue(Section, "volume", volume);
        settings.SetValue(Section, "muted", muted);
        Error error = settings.Save(SettingsPath);
        if (error != Error.Ok) GD.PushWarning($"Could not save audio settings: {error}");
    }
}
