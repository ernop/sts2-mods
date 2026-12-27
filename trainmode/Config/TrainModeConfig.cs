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
    private static bool _majorFightsOnly;
    private static bool _stageEvents;
    private static bool _whatIfSimEnabled = true;
    private static bool _mapHoverPredictorEnabled = true;
    private static bool _monsterHoverGraphEnabled = true;
    private static bool _postFightRefightEnabled = true;
    private static bool _statsModeEnabled;
    private static bool _statsModeCompactIntermission;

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

    internal static bool MajorFightsOnly
    {
        get { EnsureLoaded(); return _majorFightsOnly; }
        set
        {
            EnsureLoaded();
            if (_majorFightsOnly == value) return;
            _majorFightsOnly = value;
            Save();
            Changed?.Invoke();
        }
    }

    internal static bool StageEvents
    {
        get { EnsureLoaded(); return _stageEvents; }
        set
        {
            EnsureLoaded();
            if (_stageEvents == value) return;
            _stageEvents = value;
            Save();
            Log.Info($"[TrainingMode] stage ? events: {(value ? "on" : "off")}");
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

    internal static bool StatsModeEnabled
    {
        get { EnsureLoaded(); return _statsModeEnabled; }
        set
        {
            EnsureLoaded();
            if (_statsModeEnabled == value) return;
            _statsModeEnabled = value;
            Save();
            Log.Info($"[TrainingMode] stats mode: {(value ? "on" : "off")}");
            Changed?.Invoke();
        }
    }

    internal static bool StatsModeCompactIntermission
    {
        get { EnsureLoaded(); return _statsModeCompactIntermission; }
        set
        {
            EnsureLoaded();
            if (_statsModeCompactIntermission == value) return;
            _statsModeCompactIntermission = value;
            Save();
            Log.Info($"[TrainingMode] stats mode compact intermission: {(value ? "on" : "off")}");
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

        _majorFightsOnly = cfg.GetValue("trainmode", "major_fights_only", false).AsBool();
        _stageEvents = cfg.GetValue("trainmode", "stage_events", false).AsBool();
        _roomStagingEnabled = cfg.GetValue("trainmode", "room_staging", true).AsBool();
        _whatIfSimEnabled = cfg.GetValue("trainmode", "what_if_sim", true).AsBool();
        _mapHoverPredictorEnabled = cfg.GetValue("trainmode", "map_predictor", true).AsBool();
        _monsterHoverGraphEnabled = cfg.GetValue("trainmode", "monster_hover_graph", true).AsBool();
        _postFightRefightEnabled = cfg.GetValue("trainmode", "post_fight_refight", true).AsBool();
        _statsModeEnabled = cfg.GetValue("trainmode", "stats_mode", false).AsBool();
        _statsModeCompactIntermission = cfg.GetValue("trainmode", "stats_mode_compact_intermission", false).AsBool();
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
        cfg.SetValue("trainmode", "major_fights_only", _majorFightsOnly);
        cfg.SetValue("trainmode", "stage_events", _stageEvents);
        cfg.SetValue("trainmode", "room_staging", _roomStagingEnabled);
        cfg.SetValue("trainmode", "what_if_sim", _whatIfSimEnabled);
        cfg.SetValue("trainmode", "map_predictor", _mapHoverPredictorEnabled);
        cfg.SetValue("trainmode", "monster_hover_graph", _monsterHoverGraphEnabled);
        cfg.SetValue("trainmode", "post_fight_refight", _postFightRefightEnabled);
        cfg.SetValue("trainmode", "stats_mode", _statsModeEnabled);
        cfg.SetValue("trainmode", "stats_mode_compact_intermission", _statsModeCompactIntermission);
        if (cfg.HasSectionKey("trainmode", "allow_accept_refight"))
            cfg.EraseSectionKey("trainmode", "allow_accept_refight");
        Error result = cfg.Save(Path);
        if (result != Error.Ok)
            Log.Info($"[TrainingMode] WARNING: could not save preferences ({result})");
    }
}
