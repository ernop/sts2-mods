using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TrainMode.Core;

internal sealed record EliteEntrySpec(string Id, string DisplayName);

internal sealed record MultiEliteTargetSpec(
    string Label,
    IReadOnlyList<string> EncounterIds,
    IReadOnlyList<string> DisplayNames);

internal sealed record ParsedEncounterKey(
    IReadOnlyList<string> EncounterIds,
    decimal HpMultiplier,
    bool IsMultiElite);

internal readonly record struct LayoutPoint(float X, float Y);

internal sealed record MultiEliteLayout(Dictionary<string, LayoutPoint> Positions, float CameraScale);

internal sealed record MultiEliteMemberInput(
    string SlotName,
    float Width,
    float TemplateRelX = 0f,
    float TemplateRelY = 0f,
    bool HasTemplatePos = false);

internal sealed record MultiEliteExtraSlotInput(
    string SlotName,
    float TemplateOffsetFromAnchorX,
    float TemplateOffsetFromAnchorY);

internal sealed record MultiEliteLayoutGroupInput(
    string GroupId,
    IReadOnlyList<MultiEliteMemberInput> Members,
    IReadOnlyList<MultiEliteExtraSlotInput> ExtraSlots);

/// <summary>
/// Pure logic for special practice encounters: HP multipliers (1x, 1.5x, 2x, 3x, 5x),
/// canonical encounter keys, multi-elite combinations (pairs and full-act sets), and
/// non-overlapping enemy layout geometry.
/// </summary>
internal static class SpecialFightLogic
{
    public const string MultiEliteKeyPrefix = "MULTI_ELITE:";
    public const string HpKeyMarker = "@HP_";

    public static readonly IReadOnlyList<decimal> HpMultipliers = new[] { 1m, 1.5m, 2m, 3m, 5m };

    public static decimal GetMultiplierAt(int index) =>
        HpMultipliers[index];

    private static void ValidateMultiplier(decimal multiplier)
    {
        if (!HpMultipliers.Contains(multiplier))
            throw new ArgumentOutOfRangeException(nameof(multiplier), multiplier, "Unsupported enemy HP multiplier.");
    }

    public static string FormatMultiplier(decimal multiplier)
    {
        ValidateMultiplier(multiplier);
        return multiplier.ToString("0.##", CultureInfo.InvariantCulture) + "×";
    }

    public static string FormatMultiplierOptionLabel(decimal multiplier) =>
        FormatMultiplier(multiplier) + " HP";

    public static int ScaleHp(int baseHp, decimal multiplier)
    {
        ValidateMultiplier(multiplier);
        if (baseHp <= 0 || multiplier == 1m)
            return baseHp;
        return Math.Max(1, (int)Math.Round(baseHp * multiplier, MidpointRounding.AwayFromZero));
    }

    public static string FormatHpRange(int minHp, int maxHp, decimal multiplier)
    {
        int scaledMin = ScaleHp(minHp, multiplier);
        int scaledMax = ScaleHp(maxHp, multiplier);
        string hp = scaledMin == scaledMax
            ? $"{scaledMin} HP"
            : $"{scaledMin}–{scaledMax} HP";
        return multiplier > 1m ? $"{hp} ({FormatMultiplier(multiplier)})" : hp;
    }

    public static string BuildEncounterKey(IReadOnlyList<string> componentEncounterIds, decimal hpMultiplier)
    {
        if (componentEncounterIds == null || componentEncounterIds.Count == 0)
            throw new ArgumentException("At least one encounter ID is required.", nameof(componentEncounterIds));

        ValidateMultiplier(hpMultiplier);
        var ids = componentEncounterIds.ToList();
        if (!AreValidComponentIds(ids))
            throw new ArgumentException("Expected distinct, unmodified encounter IDs.", nameof(componentEncounterIds));

        string basePart;
        if (ids.Count == 1)
        {
            basePart = ids[0];
        }
        else
        {
            ids.Sort(StringComparer.Ordinal);
            basePart = MultiEliteKeyPrefix + string.Join("+", ids);
        }

        if (hpMultiplier <= 1m)
            return basePart;

        string token = hpMultiplier.ToString("0.##", CultureInfo.InvariantCulture).Replace('.', '_');
        return $"{basePart}{HpKeyMarker}{token}X";
    }

    private static bool AreValidComponentIds(IReadOnlyList<string> ids) =>
        ids.Count > 0 &&
        !ids.Any(id => string.IsNullOrWhiteSpace(id) || id != id.Trim() ||
            id.Contains('+') || id.Contains(HpKeyMarker, StringComparison.Ordinal) ||
            id.StartsWith(MultiEliteKeyPrefix, StringComparison.Ordinal)) &&
        ids.Distinct(StringComparer.Ordinal).Count() == ids.Count;

    public static ParsedEncounterKey ParseEncounterKey(string? key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        int marker = key.IndexOf(HpKeyMarker, StringComparison.Ordinal);
        string body = marker < 0 ? key : key[..marker];
        bool multi = body.StartsWith(MultiEliteKeyPrefix, StringComparison.Ordinal);
        string[] ids = multi ? body[MultiEliteKeyPrefix.Length..].Split('+') : new[] { body };
        if (!AreValidComponentIds(ids))
            throw new FormatException($"Invalid practice encounter key: {key}");
        foreach (decimal multiplier in HpMultipliers)
        {
            if (BuildEncounterKey(ids, multiplier) == key)
                return new ParsedEncounterKey(ids, multiplier, multi);
        }
        throw new FormatException($"Invalid practice encounter key: {key}");
    }

    public static string FormatTargetName(IReadOnlyList<string> componentDisplayNames, decimal hpMultiplier)
    {
        ValidateMultiplier(hpMultiplier);
        if (componentDisplayNames.Count == 0 || componentDisplayNames.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Every opponent needs a display name.", nameof(componentDisplayNames));
        string joined = string.Join(" + ", componentDisplayNames.Select(name => name.Trim()));
        return hpMultiplier > 1m ? $"{joined} ({FormatMultiplier(hpMultiplier)} HP)" : joined;
    }

    public static IReadOnlyList<MultiEliteTargetSpec> BuildMultiEliteSpecs(IReadOnlyList<EliteEntrySpec> actElites)
    {
        if (actElites.Any(e => string.IsNullOrWhiteSpace(e.Id) || string.IsNullOrWhiteSpace(e.DisplayName)))
            throw new ArgumentException("Each elite needs an ID and display name.", nameof(actElites));

        var ordered = actElites
            .GroupBy(e => e.Id, StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Id, StringComparer.Ordinal)
            .ToList();

        if (ordered.Count < 2)
            return Array.Empty<MultiEliteTargetSpec>();

        var result = new List<MultiEliteTargetSpec>();

        for (int i = 0; i < ordered.Count; i++)
        {
            for (int j = i + 1; j < ordered.Count; j++)
            {
                EliteEntrySpec a = ordered[i];
                EliteEntrySpec b = ordered[j];
                result.Add(new MultiEliteTargetSpec(
                    Label: $"Multi-Elite (2): {a.DisplayName} + {b.DisplayName}",
                    EncounterIds: new[] { a.Id, b.Id },
                    DisplayNames: new[] { a.DisplayName, b.DisplayName }));
            }
        }

        if (ordered.Count >= 3)
        {
            result.Add(new MultiEliteTargetSpec(
                Label: $"Multi-Elite (All {ordered.Count}): {string.Join(" + ", ordered.Select(e => e.DisplayName))}",
                EncounterIds: ordered.Select(e => e.Id).ToArray(),
                DisplayNames: ordered.Select(e => e.DisplayName).ToArray()));
        }

        return result;
    }

    public static MultiEliteLayout ComputeMultiEliteLayout(
        IReadOnlyList<MultiEliteLayoutGroupInput> groups,
        float cameraScaling,
        float baseY = 200f)
    {
        if (groups.Count < 2 || !float.IsFinite(cameraScaling) || cameraScaling <= 0)
            throw new ArgumentException("A multi-elite layout requires multiple groups and a positive camera scale.");

        // Slots use the same origin as EnemyContainer (the center of a 1920x1080 scene).
        // Keep vanilla formations intact, including the space needed after a summon.
        const float rightEdge = 960f - 15f;
        const float centerClearance = 120f;
        const float gap = 36f;
        var positions = new Dictionary<string, LayoutPoint>(StringComparer.Ordinal);
        float cursor = 0f;
        foreach (MultiEliteLayoutGroupInput group in groups)
        {
            if (group.Members.Count == 0 || group.Members.Any(m => !float.IsFinite(m.Width) || m.Width <= 0f) ||
                (group.Members.Count > 1 && group.Members.Any(m => !m.HasTemplatePos)))
                throw new ArgumentException($"Incomplete elite formation: {group.GroupId}");

            var anchor = group.Members[0];
            float left = group.Members.Min(m => m.TemplateRelX - m.Width / 2f);
            float right = group.Members.Max(m => m.TemplateRelX + m.Width / 2f);
            foreach (var extra in group.ExtraSlots)
            {
                float x = anchor.TemplateRelX + extra.TemplateOffsetFromAnchorX;
                left = Math.Min(left, x - anchor.Width / 2f);
                right = Math.Max(right, x + anchor.Width / 2f);
            }

            float dx = cursor - left;
            float dy = baseY - group.Members.Average(m => m.TemplateRelY);
            foreach (var m in group.Members)
                positions.Add(m.SlotName, new LayoutPoint(dx + m.TemplateRelX, dy + m.TemplateRelY));
            foreach (var extra in group.ExtraSlots)
                positions.Add(extra.SlotName, new LayoutPoint(
                    dx + anchor.TemplateRelX + extra.TemplateOffsetFromAnchorX,
                    dy + anchor.TemplateRelY + extra.TemplateOffsetFromAnchorY));
            cursor += right - left + gap;
        }

        float width = cursor - gap;
        float scale = Math.Min(cameraScaling, rightEdge / (width + centerClearance));
        float start = Math.Max(centerClearance, (rightEdge / scale - width) / 2f);
        foreach (string slot in positions.Keys)
            positions[slot] = positions[slot] with { X = start + positions[slot].X };
        return new MultiEliteLayout(positions, scale);
    }
}
