using System;
using Godot;
using MegaCrit.Sts2.Core.Logging;

namespace DeckView;

internal static class DeckViewConfig
{
    // The [deck] section of deckview.cfg is where the combined mod always kept this setting, so
    // reclaiming the DeckView identity also reclaims the historical config location. Save()
    // preserves foreign sections (legacy [map] keys, which the FlatMap mod migrated away from).
    private const string Path = "user://deckview.cfg";

    private static bool _loaded;
    private static bool _canSave = true;
    private static bool _miniDeck = true;
    private static bool _enhancedSelection;
    private static bool _enhancedSort = true;
    private static DeckSortState _sortState = new();

    internal static event Action<bool>? EnhancedSelectionChanged;
    internal static event Action<bool>? EnhancedSortChanged;

    internal static bool MiniDeck
    {
        get { EnsureLoaded(); return _miniDeck; }
        set
        {
            EnsureLoaded();
            if (_miniDeck == value) return;
            _miniDeck = value;
            Save();
        }
    }

    // Stronger selection outline highlight + live chosen count on multi-card selection screens.
    // Default false so vanilla selection appearance is unchanged unless opted in.
    internal static bool EnhancedSelection
    {
        get { EnsureLoaded(); return _enhancedSelection; }
        set
        {
            EnsureLoaded();
            if (_enhancedSelection == value) return;
            _enhancedSelection = value;
            Save();
            Log.Info($"[DeckView] enhanced selection highlight & counter: {(value ? "on" : "off")}");
            EnhancedSelectionChanged?.Invoke(value);
        }
    }

    // Persistent multi-sort state, fixed secondary Obtained/Cost ordering, and gentle sort indicators.
    // Default true.
    internal static bool EnhancedSort
    {
        get { EnsureLoaded(); return _enhancedSort; }
        set
        {
            EnsureLoaded();
            if (_enhancedSort == value) return;
            _enhancedSort = value;
            Save();
            Log.Info($"[DeckView] enhanced deck sort: {(value ? "on" : "off")}");
            EnhancedSortChanged?.Invoke(value);
        }
    }

    internal static DeckSortState SortState
    {
        get { EnsureLoaded(); return _sortState; }
        set
        {
            EnsureLoaded();
            string next = value.Serialize();
            if (_sortState.Serialize() == next) return;
            _sortState = value;
            Save();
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
            Log.Info($"[DeckView] WARNING: could not read preferences ({result}); " +
                     "using defaults without overwriting the file");
            return;
        }

        _miniDeck = cfg.GetValue("deck", "mini", true).AsBool();
        _enhancedSelection = cfg.GetValue("deck", "enhanced_selection", false).AsBool();
        _enhancedSort = cfg.GetValue("deck", "enhanced_sort", true).AsBool();
        string rawSort = cfg.GetValue("deck", "sort_order", DeckSortState.DefaultSerialized).AsString();
        _sortState = DeckSortState.Parse(rawSort);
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
            Log.Info($"[DeckView] WARNING: could not preserve preferences ({loadResult}); save skipped");
            return;
        }
        cfg.SetValue("deck", "mini", _miniDeck);
        cfg.SetValue("deck", "enhanced_selection", _enhancedSelection);
        cfg.SetValue("deck", "enhanced_sort", _enhancedSort);
        cfg.SetValue("deck", "sort_order", _sortState.Serialize());
        Error result = cfg.Save(Path);
        if (result != Error.Ok)
            Log.Info($"[DeckView] WARNING: could not save preferences ({result})");
    }
}
