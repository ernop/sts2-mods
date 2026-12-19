using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace FlatMap;

internal static class FlatMapConfig
{
    private const string Path = "user://flatmap.cfg";
    // Pre-flip, the combined DeckView mod stored the map settings here; read once as the seed for
    // a fresh flatmap.cfg. Only [map] flat migrates — compress starts at the smooth-map ON default.
    // Never written.
    private const string LegacyPath = "user://deckview.cfg";

    private static bool _loaded;
    private static bool _canSave = true;
    private static bool _preferFlatMap = true;
    // Compress defaults ON (2026-11-19): uses the smooth continuous rail-and-curvature layout
    // with rim-fanned S-curve paths. Toggling it OFF shows exact vanilla 1:1 columns with
    // straight paths. The user's explicit choice persists across sessions.
    private static bool _compressMap = true;
    // Ghosting unreachable-and-unvisited rooms defaults OFF (2026-08-02): vanilla has no
    // reachability concept, so new users see every room at the vanilla tint until they opt in.
    private static bool _hideUnreachable;
    private static bool _dumpMapGraph;

    internal static bool PreferFlatMap
    {
        get { EnsureLoaded(); return _preferFlatMap; }
        set
        {
            EnsureLoaded();
            if (_preferFlatMap == value) return;
            _preferFlatMap = value;
            Save();
        }
    }

    internal static bool CompressMap
    {
        get { EnsureLoaded(); return _compressMap; }
        set
        {
            EnsureLoaded();
            if (_compressMap == value) return;
            _compressMap = value;
            Save();
        }
    }

    internal static bool HideUnreachable
    {
        get { EnsureLoaded(); return _hideUnreachable; }
        set
        {
            EnsureLoaded();
            if (_hideUnreachable == value) return;
            _hideUnreachable = value;
            Save();
        }
    }

    // Developer-only opt-in. New and upgraded users default to no graph dumps.
    internal static bool DumpMapGraph
    {
        get { EnsureLoaded(); return _dumpMapGraph; }
    }

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;

        var cfg = new ConfigFile();
        Error result = cfg.Load(Path);
        if (result == Error.FileNotFound)
        {
            // First run under the new identity: adopt the legacy flat-map preference if present.
            var legacy = new ConfigFile();
            if (legacy.Load(LegacyPath) == Error.Ok)
            {
                _preferFlatMap = legacy.GetValue("map", "flat", true).AsBool();
                _dumpMapGraph = legacy.GetValue("debug", "dump_map_graph", false).AsBool();
            }
            return;
        }
        if (result != Error.Ok)
        {
            _canSave = false;
            Log.Info($"[FlatMap] WARNING: could not read preferences ({result}); " +
                     "using defaults without overwriting the file");
            return;
        }

        _preferFlatMap = cfg.GetValue("map", "flat", true).AsBool();
        _compressMap = cfg.GetValue("map", "compress", true).AsBool();
        _hideUnreachable = cfg.GetValue("map", "hide_unreachable", false).AsBool();
        _dumpMapGraph = cfg.GetValue("debug", "dump_map_graph", false).AsBool();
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
            Log.Info($"[FlatMap] WARNING: could not preserve preferences ({loadResult}); save skipped");
            return;
        }
        cfg.SetValue("map", "flat", _preferFlatMap);
        cfg.SetValue("map", "compress", _compressMap);
        cfg.SetValue("map", "hide_unreachable", _hideUnreachable);
        Error result = cfg.Save(Path);
        if (result != Error.Ok)
            Log.Info($"[FlatMap] WARNING: could not save preferences ({result})");
    }
}
