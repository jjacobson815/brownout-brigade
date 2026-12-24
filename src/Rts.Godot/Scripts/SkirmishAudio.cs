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
        "unit_ready", "order", "low_power", "base_attack", "victory", "defeat"
    ];

    private readonly AudioStreamPlayer[] _voices = new AudioStreamPlayer[MaxVoices];
    private readonly AudioStream[] _streams = new AudioStream[Names.Length];
    private readonly SoundRepeatGate _gate = new();
    private bool _paused;

    public float Volume { get; private set; } = 0.65f;
    public bool Muted { get; private set; }
    public int ActiveVoiceCount => _voices.Count(v => v is not null && v.Playing);
    public bool IsPaused => _paused;

    public override void _Ready()
    {
        var settings = new ConfigFile();
        if (settings.Load(SettingsPath) == Error.Ok)
        {
            float saved = (float)settings.GetValue(Section, "volume", Volume).AsDouble();
            Volume = float.IsFinite(saved) ? Mathf.Clamp(saved, 0f, 1f) : 0.65f;
            Muted = settings.GetValue(Section, "muted", false).AsBool();
        }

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
        AudioStreamPlayer? free = null;
        for (int i = first; i < limit; i++)
            if (!_voices[i].Playing) { free = _voices[i]; break; }

        if (free is null && sound is SkirmishSound.Victory or SkirmishSound.Defeat)
        {
            // Outcome is more important than an ordinary UI cue.
            free = _voices[MaxVoices - 1];
            free.Stop();
        }
        if (free is null) return false;

        free.Stream = _streams[(int)sound];
        free.Play();
        _gate.Record(sound, tick);
        return true;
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
        SaveSettings();
    }

    public void SetMuted(bool muted)
    {
        Muted = muted;
        if (muted) StopAll();
        ApplyVolume();
        SaveSettings();
    }

    private void StopAll()
    {
        foreach (var voice in _voices)
            if (voice is not null) voice.Stop();
    }

    private void ApplyVolume()
    {
        // Leave headroom for several voices playing simultaneously.
        float gain = Muted ? 0f : Volume * .24f;
        foreach (var voice in _voices)
            if (voice is not null) voice.VolumeDb = gain > 0 ? Mathf.LinearToDb(gain) : -80f;
    }

    private void SaveSettings()
    {
        var settings = new ConfigFile();
        settings.Load(SettingsPath); // Preserve the display settings in the same file.
        settings.SetValue(Section, "volume", Volume);
        settings.SetValue(Section, "muted", Muted);
        Error error = settings.Save(SettingsPath);
        if (error != Error.Ok) GD.PushWarning($"Could not save audio settings: {error}");
    }
}
