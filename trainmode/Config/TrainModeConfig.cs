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
    private static bool _whatIfSimEnabled = true;
    private static bool _mapHoverPredictorEnabled = true;
    private static bool _monsterHoverGraphEnabled = true;
    private static bool _postFightRefightEnabled = true;
    private static bool _allowAcceptRefightResult = false;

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

    internal static bool MonsterHoverGraphEnabled
    {
        get { EnsureLoaded(); return _monsterHoverGraphEnabled; }
        set
        {
            EnsureLoaded();
            if (_monsterHoverGraphEnabled == value) return;
            _monsterHoverGraphEnabled = value;
            Save();
            Log.Info($"[TrainingMode] combat monster hover graph: {(value ? "on" : "off")}");
            Changed?.Invoke();
        }
    }

    internal static bool PostFightRefightEnabled
    {
        get { EnsureLoaded(); return _postFightRefightEnabled; }
        set
        {
            EnsureLoaded();
            if (_postFightRefightEnabled == value) return;
            _postFightRefightEnabled = value;
            Save();
            Log.Info($"[TrainingMode] post-fight refight analysis: {(value ? "on" : "off")}");
            Changed?.Invoke();
        }
    }

    internal static bool AllowAcceptRefightResult
    {
        get { EnsureLoaded(); return _allowAcceptRefightResult; }
        set
        {
            EnsureLoaded();
            if (_allowAcceptRefightResult == value) return;
            _allowAcceptRefightResult = value;
            Save();
            Log.Info($"[TrainingMode] allow accepting refight result (invalidates run): {(value ? "on" : "off")}");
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
        _whatIfSimEnabled = cfg.GetValue("trainmode", "what_if_sim", true).AsBool();
        _mapHoverPredictorEnabled = cfg.GetValue("trainmode", "map_predictor", true).AsBool();
        _monsterHoverGraphEnabled = cfg.GetValue("trainmode", "monster_hover_graph", true).AsBool();
        _postFightRefightEnabled = cfg.GetValue("trainmode", "post_fight_refight", true).AsBool();
        _allowAcceptRefightResult = cfg.GetValue("trainmode", "allow_accept_refight", false).AsBool();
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
        cfg.SetValue("trainmode", "what_if_sim", _whatIfSimEnabled);
        cfg.SetValue("trainmode", "map_predictor", _mapHoverPredictorEnabled);
        cfg.SetValue("trainmode", "monster_hover_graph", _monsterHoverGraphEnabled);
        cfg.SetValue("trainmode", "post_fight_refight", _postFightRefightEnabled);
        cfg.SetValue("trainmode", "allow_accept_refight", _allowAcceptRefightResult);
        Error result = cfg.Save(Path);
        if (result != Error.Ok)
            Log.Info($"[TrainingMode] WARNING: could not save preferences ({result})");
    }
}
