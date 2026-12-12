using System;
using System.Reflection;
using System.Threading;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;
using MegaCrit.Sts2.Core.Saves.Test;

namespace TrainMode.Sandbox;

/// <summary>
/// Discovery and tutorial hooks mutate Progress before a file save, sometimes bypassing
/// SaveManager.SaveProgressFile entirely. Give practice its own profile and virtual store.
/// </summary>
internal sealed class SandboxProfile
{
    private static readonly FieldInfo MockInstance = Reflect.Field(typeof(SaveManager), "_mockInstance");
    private readonly SaveManager? _previousOverride = (SaveManager?)MockInstance.GetValue(null);
    private readonly SaveManager _previous = SaveManager.Instance;
    private readonly SaveManager _practice;

    // A delayed async callback must still see its own discarded profile, even during a later trial.
    private static readonly AsyncLocal<SaveManager?> Origin = new();
    private static SaveManager? _mounted;
    internal static bool IsDetachedCall => Origin.Value != null && Origin.Value != _mounted;
    internal static SaveManager? CallingProfile => Origin.Value;

    internal SandboxProfile()
    {
        var store = new MockGodotFileIo("user://trainmode_memory") { getCurrentTime = () => DateTimeOffset.UtcNow };
        _practice = new SaveManager(store);
        int id = _previous.CurrentProfileId;
        _practice.InitProfileId(id);
        SerializableProgress progress = _previous.Progress.ToSerializable();
        progress.SchemaVersion = _practice.GetLatestSchemaVersion<SerializableProgress>();
        store.WriteFile(ProgressSaveManager.GetProgressPathForProfile(id), SaveManager.ToJson(progress));
        store.WriteFile(PrefsSaveManager.GetPrefsPath(id), SaveManager.ToJson(_previous.PrefsSave));
        store.WriteFile(SettingsSaveManager.settingsSaveFileName, SaveManager.ToJson(_previous.SettingsSave));
        if (!_practice.InitSettingsData().Success || !_practice.InitPrefsData().Success ||
            !_practice.InitProgressData().Success || ReferenceEquals(_practice.Progress, _previous.Progress))
            throw new InvalidOperationException("Could not load a private practice profile.");
    }

    internal void Mount()
    {
        _mounted = _practice;
        Origin.Value = _practice;
        SaveManager.MockInstanceForTesting(_practice);
        if (SaveManager.Instance != _practice)
            throw new InvalidOperationException("Practice profile was not installed.");
    }

    internal void Restore()
    {
        if (_previousOverride == null)
            SaveManager.ClearInstanceForTesting();
        else
            SaveManager.MockInstanceForTesting(_previousOverride);
        Origin.Value = null;
        _mounted = null;
        if (SaveManager.Instance != _previous)
            throw new InvalidOperationException("Original profile did not return.");
    }
}
