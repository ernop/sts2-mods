using System;
using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace TrainMode;

internal static class TrainModeConfig
{
    private const string Path = "user://trainmode.cfg";

    private static bool _loaded;
    private static bool _canSave = true;
    private static bool _roomStagingEnabled = true;
    private static bool _stageUtilityRooms = true;
    private static bool _whatIfSimEnabled = true;
    private static bool _mapHoverPredictorEnabled = true;

    internal static event Action? Changed;

    internal static bool RoomStagingEnabled
    {
        get { EnsureLoaded(); return _roomStagingEnabled; }
        set
        {
            EnsureLoaded();
            if (_roomStagingEnabled == value) return;
            _roomStagingEnabled = value;
            Save();
            Log.Info($"[TrainingMode] room staging: {(value ? "on" : "off")}");
            Changed?.Invoke();
        }
    }

    internal static bool StageUtilityRooms
    {
        get { EnsureLoaded(); return _stageUtilityRooms; }
        set
        {
            EnsureLoaded();
            if (_stageUtilityRooms == value) return;
            _stageUtilityRooms = value;
            Save();
            Log.Info($"[TrainingMode] stage shop/treasure/rest rooms: {(value ? "on" : "off")}");
            Changed?.Invoke();
        }
    }

    internal static bool WhatIfSimEnabled
    {
        get { EnsureLoaded(); return _whatIfSimEnabled; }
        set
        {
            EnsureLoaded();
            if (_whatIfSimEnabled == value) return;
            _whatIfSimEnabled = value;
            Save();
            Log.Info($"[TrainingMode] decision-point what-if simulator: {(value ? "on" : "off")}");
            Changed?.Invoke();
        }
    }

    internal static bool MapHoverPredictorEnabled
    {
        get { EnsureLoaded(); return _mapHoverPredictorEnabled; }
        set
        {
            EnsureLoaded();
            if (_mapHoverPredictorEnabled == value) return;
            _mapHoverPredictorEnabled = value;
            Save();
            Log.Info($"[TrainingMode] map hover distribution predictor: {(value ? "on" : "off")}");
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
            Log.Info($"[TrainingMode] WARNING: could not read preferences ({result}); " +
                     "using defaults without overwriting the file");
            return;
        }

        _roomStagingEnabled = cfg.GetValue("trainmode", "room_staging", true).AsBool();
        _stageUtilityRooms = cfg.GetValue("trainmode", "stage_utility", true).AsBool();
        _whatIfSimEnabled = cfg.GetValue("trainmode", "what_if_sim", true).AsBool();
        _mapHoverPredictorEnabled = cfg.GetValue("trainmode", "map_predictor", true).AsBool();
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
            Log.Info($"[TrainingMode] WARNING: could not preserve preferences ({loadResult}); save skipped");
            return;
        }
        cfg.SetValue("trainmode", "room_staging", _roomStagingEnabled);
        cfg.SetValue("trainmode", "stage_utility", _stageUtilityRooms);
        cfg.SetValue("trainmode", "what_if_sim", _whatIfSimEnabled);
        cfg.SetValue("trainmode", "map_predictor", _mapHoverPredictorEnabled);
        Error result = cfg.Save(Path);
        if (result != Error.Ok)
            Log.Info($"[TrainingMode] WARNING: could not save preferences ({result})");
    }
}
