using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace DeckView;

/// <summary>
/// The four sort criteria on STS2's Deck View screen (Obtained, Card Type, Cost, A - Z).
/// Pure, game-independent logic shared with offline unit tests in layout/.
/// </summary>
public enum DeckSortKey
{
    Obtained = 0,
    CardType = 1,
    Cost = 2,
    Alphabet = 3,
}

public readonly record struct DeckSortCriterion(DeckSortKey Key, bool Descending);

/// <summary>
/// Pure snapshot of a card's sort attributes so sorting is deterministic and testable offline.
/// </summary>
public readonly record struct CardSortInfo(
    int ObtainedIndex,
    int CardTypeOrder,
    int EnergyCost,
    bool CostsX,
    bool IsUnplayableCost,
    string Title,
    string TieId);

/// <summary>
/// Pure state machine, persistence codec, and multi-key comparator for Deck View sorting.
/// </summary>
public sealed class DeckSortState
{
    public const string DefaultSerialized = "obtained:asc,type:asc,cost:asc,alpha:asc";

    private readonly DeckSortCriterion[] _order;

    public DeckSortState()
        : this(DefaultCriteria())
    {
    }

    public DeckSortState(IEnumerable<DeckSortCriterion> criteria)
    {
        var list = new List<DeckSortCriterion>(4);
        var seen = new HashSet<DeckSortKey>();
        foreach (DeckSortCriterion c in criteria)
        {
            if (Enum.IsDefined(typeof(DeckSortKey), c.Key) && seen.Add(c.Key))
                list.Add(c);
        }
        foreach (DeckSortCriterion fallback in DefaultCriteria())
        {
            if (seen.Add(fallback.Key))
                list.Add(fallback);
        }
        _order = list.ToArray();
    }

    public IReadOnlyList<DeckSortCriterion> Order => _order;

    public DeckSortCriterion Primary => _order[0];

    public DeckSortCriterion Secondary => _order[1];

    /// <summary>
    /// Whether the secondary tiebreaker can ever affect ordering.
    /// Obtained order assigns a unique index to every card instance, so no ties exist when
    /// Obtained is primary; all other primary criteria (Card Type, Cost, A - Z) can tie.
    /// </summary>
    public bool HasActiveSecondary => _order[0].Key != DeckSortKey.Obtained;

    public int PriorityOf(DeckSortKey key)
    {
        for (int i = 0; i < _order.Length; i++)
        {
            if (_order[i].Key == key)
                return i;
        }
        return _order.Length;
    }

    public DeckSortCriterion GetCriterion(DeckSortKey key)
    {
        for (int i = 0; i < _order.Length; i++)
        {
            if (_order[i].Key == key)
                return _order[i];
        }
        return new DeckSortCriterion(key, false);
    }

    /// <summary>
    /// Apply a user click on one of the four sort buttons:
    /// - Clicking the current primary (#1) flips its direction (asc <-> desc).
    /// - Clicking the visible secondary (#2) promotes it to #1 preserving its shown direction,
    ///   and demotes #1 to #2 preserving its direction.
    /// - Clicking an inactive sorter (#3 or #4) promotes it to #1 in Ascending (natural) order,
    ///   and demotes #1 to #2 preserving its direction.
    /// </summary>
    public DeckSortState OnSorterClicked(DeckSortKey clicked)
    {
        int idx = PriorityOf(clicked);
        var next = new DeckSortCriterion[_order.Length];

        if (idx == 0)
        {
            Array.Copy(_order, next, _order.Length);
            next[0] = new DeckSortCriterion(clicked, !_order[0].Descending);
            return new DeckSortState(next);
        }

        // Preserve direction when promoting a visible secondary (#2); inactive (#3/#4) start ascending.
        bool preserveDir = idx == 1 && HasActiveSecondary;
        bool newDesc = preserveDir && _order[idx].Descending;
        next[0] = new DeckSortCriterion(clicked, newDesc);

        int dst = 1;
        for (int i = 0; i < _order.Length; i++)
        {
            if (i == idx) continue;
            next[dst++] = _order[i];
        }
        return new DeckSortState(next);
    }

    public string Serialize() =>
        string.Join(",", _order.Select(c => $"{KeyToToken(c.Key)}:{(c.Descending ? "desc" : "asc")}"));

    public static DeckSortState Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new DeckSortState();

        var parsed = new List<DeckSortCriterion>(4);
        foreach (string part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string[] pair = part.Split(':', StringSplitOptions.TrimEntries);
            if (pair.Length == 0 || !TryTokenToKey(pair[0], out DeckSortKey key))
                continue;
            bool desc = pair.Length > 1 && pair[1].Equals("desc", StringComparison.OrdinalIgnoreCase);
            parsed.Add(new DeckSortCriterion(key, desc));
        }
        return new DeckSortState(parsed);
    }

    /// <summary>
    /// Compare two cards according to this multi-sort priority stack.
    /// Cost sorts numeric playable costs (0, 1, 2, ...), then X-cost, then unplayable (-1).
    /// Obtained uses each card's true deck-pile index even when Obtained is secondary/tertiary.
    /// </summary>
    public int Compare(CardSortInfo a, CardSortInfo b, CultureInfo? culture = null)
    {
        CultureInfo effectiveCulture = culture ?? CultureInfo.InvariantCulture;
        for (int i = 0; i < _order.Length; i++)
        {
            DeckSortCriterion c = _order[i];
            int cmp = c.Key switch
            {
                DeckSortKey.Obtained => a.ObtainedIndex.CompareTo(b.ObtainedIndex),
                DeckSortKey.CardType => a.CardTypeOrder.CompareTo(b.CardTypeOrder),
                DeckSortKey.Cost => CostSortValue(a).CompareTo(CostSortValue(b)),
                DeckSortKey.Alphabet => string.Compare(a.Title, b.Title, effectiveCulture, CompareOptions.None),
                _ => 0,
            };
            if (cmp != 0)
                return c.Descending ? -cmp : cmp;
        }

        int idCmp = string.CompareOrdinal(a.TieId, b.TieId);
        return idCmp != 0 ? idCmp : a.ObtainedIndex.CompareTo(b.ObtainedIndex);
    }

    private static int CostSortValue(CardSortInfo info)
    {
        if (info.IsUnplayableCost) return int.MaxValue;
        if (info.CostsX) return int.MaxValue - 1;
        return info.EnergyCost;
    }

    private static DeckSortCriterion[] DefaultCriteria() => new[]
    {
        new DeckSortCriterion(DeckSortKey.Obtained, false),
        new DeckSortCriterion(DeckSortKey.CardType, false),
        new DeckSortCriterion(DeckSortKey.Cost, false),
        new DeckSortCriterion(DeckSortKey.Alphabet, false),
    };

    private static string KeyToToken(DeckSortKey key) => key switch
    {
        DeckSortKey.Obtained => "obtained",
        DeckSortKey.CardType => "type",
        DeckSortKey.Cost => "cost",
        DeckSortKey.Alphabet => "alpha",
        _ => "obtained",
    };

    private static bool TryTokenToKey(string token, out DeckSortKey key)
    {
        switch (token.ToLowerInvariant())
        {
            case "obtained":
                key = DeckSortKey.Obtained;
                return true;
            case "type":
                key = DeckSortKey.CardType;
                return true;
            case "cost":
                key = DeckSortKey.Cost;
                return true;
            case "alpha":
                key = DeckSortKey.Alphabet;
                return true;
            default:
                key = default;
                return false;
        }
    }
}

/// <summary>
/// Pure formatter for the card-selection progress counter (e.g., "8 / 10 selected").
/// </summary>
public static class SelectionCountFormatter
{
    public const string CounterColorHex = "#5CEBFF";

    /// <summary>
    /// Returns true when a selection screen benefits from showing a live chosen count
    /// (multi-card pick or manual-confirmation pick). Single immediate picks (min=1, max=1,
    /// no manual confirmation) advance immediately on the first click.
    /// </summary>
    public static bool ShouldShowCounter(int minSelect, int maxSelect, int availableCount, bool requireManualConfirmation)
    {
        int effectiveMax = Math.Min(maxSelect, availableCount);
        if (effectiveMax <= 0)
            return false;
        if (effectiveMax > 1)
            return true;
        return requireManualConfirmation || minSelect == 0;
    }

    /// <summary>
    /// Format the plain-text counter portion, e.g. "8 / 10 selected" or "3 selected".
    /// </summary>
    public static string FormatPlain(int selectedCount, int minSelect, int maxSelect, int availableCount)
    {
        int clampedSelected = Math.Max(0, selectedCount);
        int effectiveMax = Math.Min(maxSelect, availableCount);
        int effectiveMin = Math.Min(Math.Max(0, minSelect), effectiveMax);

        // Unlimited / "choose any number" (e.g. min=0, max >= available or huge sentinel)
        bool unlimited = effectiveMin == 0 && (maxSelect >= 999 || (availableCount > 0 && maxSelect >= availableCount && maxSelect > 20));
        if (unlimited)
            return $"{clampedSelected} selected";

        if (effectiveMin > 0 && effectiveMin != effectiveMax)
            return $"{clampedSelected} / {effectiveMax} selected (min {effectiveMin})";

        return $"{clampedSelected} / {effectiveMax} selected";
    }

    /// <summary>
    /// Append the styled counter cleanly onto a vanilla BBCode prompt, preserving any outer
    /// [center]...[/center] wrapper used by screens such as NDeckEnchantSelectScreen.
    /// </summary>
    public static string FormatPromptWithCounter(string basePrompt, int selectedCount, int minSelect, int maxSelect, int availableCount)
    {
        string badge = $"   [color={CounterColorHex}][b]{FormatPlain(selectedCount, minSelect, maxSelect, availableCount)}[/b][/color]";
        const string closeCenter = "[/center]";
        if (basePrompt.EndsWith(closeCenter, StringComparison.Ordinal))
        {
            string inner = basePrompt[..^closeCenter.Length];
            return inner + badge + closeCenter;
        }
        return basePrompt + badge;
    }
}
