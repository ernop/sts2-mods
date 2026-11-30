using System;
using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace PlayFast;

internal static class PlayFastConfig
{
    private const string Path = "user://playfast.cfg";

    private static bool _loaded;
    private static bool _canSave = true;
    private static bool _fastCombat = true;
    private static bool _fastGameOver = true;
    private static bool _fastRooms = true;

    internal static event Action? Changed;

    internal static bool FastCombat
    {
        get { EnsureLoaded(); return _fastCombat; }
        set
        {
            EnsureLoaded();
            if (_fastCombat == value) return;
            _fastCombat = value;
            Save();
            Log.Info($"[PlayFast] combat & end-turn speedup: {(value ? "on" : "off")}");
            Changed?.Invoke();
        }
    }

    internal static bool FastGameOver
    {
        get { EnsureLoaded(); return _fastGameOver; }
        set
        {
            EnsureLoaded();
            if (_fastGameOver == value) return;
            _fastGameOver = value;
            Save();
            Log.Info($"[PlayFast] game over & post-run speedup: {(value ? "on" : "off")}");
            Changed?.Invoke();
        }
    }

    internal static bool FastRooms
    {
        get { EnsureLoaded(); return _fastRooms; }
        set
        {
            EnsureLoaded();
            if (_fastRooms == value) return;
            _fastRooms = value;
            Save();
            Log.Info($"[PlayFast] rooms, rewards & transitions speedup: {(value ? "on" : "off")}");
            Changed?.Invoke();
        }
    }

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;

        var cfg = new ConfigFile();
        Error result = cfg.Load(Path);
        if (result == Error.FileNotFound)
            return;
        if (result != Error.Ok)
        {
            _canSave = false;
            Log.Info($"[PlayFast] WARNING: could not read preferences ({result}); " +
                     "using defaults without overwriting the file");
            return;
        }

        _fastCombat = cfg.GetValue("playfast", "combat", true).AsBool();
        _fastGameOver = cfg.GetValue("playfast", "gameover", true).AsBool();
        _fastRooms = cfg.GetValue("playfast", "rooms", true).AsBool();
    }

    private static void Save()
    {
        if (!_canSave)
            return;
        var cfg = new ConfigFile();
        Error loadResult = cfg.Load(Path);
        if (loadResult != Error.Ok && loadResult != Error.FileNotFound)
        {
            _canSave = false;
            Log.Info($"[PlayFast] WARNING: could not preserve preferences ({loadResult}); save skipped");
            return;
        }
        cfg.SetValue("playfast", "combat", _fastCombat);
        cfg.SetValue("playfast", "gameover", _fastGameOver);
        cfg.SetValue("playfast", "rooms", _fastRooms);
        Error result = cfg.Save(Path);
        if (result != Error.Ok)
            Log.Info($"[PlayFast] WARNING: could not save preferences ({result})");
    }
}
